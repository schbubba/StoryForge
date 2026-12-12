using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace StoryForge.App.Storage.Projects;

/// <summary>What the renderer reported after writing the episode.</summary>
public sealed record EpisodeRenderReceipt(
    string OutputPath,
    double DurationSeconds,
    int Frames,
    int VideoStreams,
    int AudioStreams,
    int SubtitleStreams);

/// <summary>A renderer could not run or reported a failure.</summary>
public sealed class EpisodeRenderException : Exception
{
    public EpisodeRenderException(string message)
        : base(message)
    {
    }

    public EpisodeRenderException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Renders a stored timeline to an MP4. Implemented in Python.</summary>
public interface IEpisodeRenderer
{
    Task<EpisodeRenderReceipt> RenderAsync(
        string timelinePath,
        string projectDirectory,
        string outputPath,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs <c>python -m inference.media.assembly</c>. The renderer owns ffmpeg,
/// mixing, Ken Burns moves and loudness; this class only starts the process,
/// checks the exit code and reads the receipt.
/// </summary>
public sealed class PythonEpisodeRenderer : IEpisodeRenderer
{
    private const int StopTimeoutMilliseconds = 5_000;

    private readonly string? _pythonExecutable;
    private readonly string? _pythonPath;

    public PythonEpisodeRenderer(string? pythonExecutable = null, string? pythonPath = null)
    {
        _pythonExecutable = string.IsNullOrWhiteSpace(pythonExecutable)
            ? null
            : pythonExecutable.Trim();
        _pythonPath = string.IsNullOrWhiteSpace(pythonPath) ? null : pythonPath.Trim();
    }

    public async Task<EpisodeRenderReceipt> RenderAsync(
        string timelinePath,
        string projectDirectory,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timelinePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var python = _pythonExecutable ?? FindPython();
        var moduleRoot = _pythonPath ?? FindModuleRoot() ?? FindModuleRoot(python);
        var receiptPath = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(timelinePath)!,
            $"render-{Guid.NewGuid():N}.json");
        var start = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("inference.media.assembly");
        start.ArgumentList.Add("--timeline");
        start.ArgumentList.Add(timelinePath);
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(projectDirectory);
        start.ArgumentList.Add("--out");
        start.ArgumentList.Add(outputPath);
        start.ArgumentList.Add("--json-out");
        start.ArgumentList.Add(receiptPath);
        if (moduleRoot is not null)
        {
            var existing = Environment.GetEnvironmentVariable("PYTHONPATH");
            start.Environment["PYTHONPATH"] = string.IsNullOrWhiteSpace(existing)
                ? moduleRoot
                : moduleRoot + System.IO.Path.PathSeparator + existing;
        }

        int exitCode;
        string stderr;
        Process? process = null;
        try
        {
            process = Process.Start(start)
                ?? throw new EpisodeRenderException("The Python renderer did not start.");
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            stderr = await errorTask.ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            if (process is not null)
            {
                StopProcessTree(process);
            }

            throw;
        }
        catch (EpisodeRenderException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new EpisodeRenderException(
                $"The Python renderer could not start: {exception.Message}", exception);
        }
        finally
        {
            process?.Dispose();
        }

        if (exitCode != 0)
        {
            throw new EpisodeRenderException(
                $"The renderer failed (exit {exitCode}): {stderr.Trim()}");
        }

        if (!File.Exists(receiptPath))
        {
            throw new EpisodeRenderException(
                "The renderer reported success but wrote no receipt.");
        }

        try
        {
            await using var stream = File.OpenRead(receiptPath);
            var receipt = await JsonSerializer
                .DeserializeAsync<Receipt>(
                    stream,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new EpisodeRenderException("The renderer receipt is empty.");
            return new EpisodeRenderReceipt(
                receipt.Output ?? outputPath,
                receipt.DurationSeconds,
                receipt.Frames,
                receipt.VideoStreams,
                receipt.AudioStreams,
                receipt.SubtitleStreams);
        }
        catch (JsonException exception)
        {
            throw new EpisodeRenderException(
                "The renderer receipt is not valid JSON.", exception);
        }
        finally
        {
            try
            {
                File.Delete(receiptPath);
            }
            catch (IOException)
            {
                // A leftover receipt does not change the render outcome.
            }
        }
    }

    /// <summary>
    /// Ends the renderer and every child it started, so ffmpeg cannot keep
    /// writing to the output after Ctrl+C. A cleanup failure must not replace
    /// the cancellation that asked for it.
    /// </summary>
    private static void StopProcessTree(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            StopWindowsProcessTree(process);
        }
        else
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or System.ComponentModel.Win32Exception
                or AggregateException)
            {
                // The renderer or one of its children had already exited.
            }
        }

        process.WaitForExit(StopTimeoutMilliseconds);
    }

    /// <summary>
    /// .NET ends a process before it collects the children on Windows, so a
    /// child such as ffmpeg survives <c>Kill(entireProcessTree: true)</c>.
    /// taskkill walks the tree before it ends anything.
    /// </summary>
    private static void StopWindowsProcessTree(Process process)
    {
        try
        {
            var kill = new ProcessStartInfo(System.IO.Path.Combine(
                Environment.SystemDirectory, "taskkill.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            kill.ArgumentList.Add("/PID");
            kill.ArgumentList.Add(process.Id.ToString(CultureInfo.InvariantCulture));
            kill.ArgumentList.Add("/T");
            kill.ArgumentList.Add("/F");
            using var taskkill = Process.Start(kill);
            taskkill?.WaitForExit(StopTimeoutMilliseconds);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            // taskkill is best effort; the renderer itself is ended below.
        }

        if (!process.HasExited)
        {
            try
            {
                process.Kill();
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                // The renderer exited before it could be ended.
            }
        }
    }

    /// <summary>
    /// Finds the project virtual environment or falls back to the interpreter on
    /// PATH. It never embeds an absolute user path.
    /// </summary>
    public static string FindPython()
    {
        foreach (var candidate in PythonCandidates())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var executable = OperatingSystem.IsWindows() ? "python.exe" : "python3";
        return ResolveOnPath(executable, Environment.GetEnvironmentVariable("PATH"))
            ?? throw new EpisodeRenderException(
                "No Python interpreter was found on PATH; install Python or configure "
                + "an absolute interpreter path.");
    }

    /// <summary>
    /// Finds one executable in an absolute PATH directory. Relative entries are
    /// skipped: on Windows a bare name searches the current directory first, and
    /// a project bundle can contain a planted python.exe.
    /// </summary>
    internal static string? ResolveOnPath(string executable, string? path)
    {
        if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var entry in path.Split(
            System.IO.Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim().Trim('"');
            if (!System.IO.Path.IsPathRooted(directory))
            {
                continue;
            }

            var candidate = System.IO.Path.Combine(directory, executable);
            if (File.Exists(candidate))
            {
                return System.IO.Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    /// <summary>The directory that contains the <c>inference</c> package.</summary>
    public static string? FindModuleRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var package = System.IO.Path.Combine(directory.FullName, "src", "inference");
            if (Directory.Exists(package))
            {
                return System.IO.Path.Combine(directory.FullName, "src");
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static IEnumerable<string> PythonCandidates()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            yield return System.IO.Path.Combine(
                directory.FullName, ".venv", "Scripts", "python.exe");
            yield return System.IO.Path.Combine(
                directory.FullName, ".venv", "bin", "python");
            directory = directory.Parent;
        }
    }

    private static string? FindModuleRoot(string python)
    {
        if (System.IO.Path.IsPathRooted(python))
        {
            var directory = new DirectoryInfo(System.IO.Path.GetDirectoryName(python)!);
            while (directory is not null)
            {
                var package = System.IO.Path.Combine(directory.FullName, "src", "inference");
                if (Directory.Exists(package))
                {
                    return System.IO.Path.Combine(directory.FullName, "src");
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    private sealed record Receipt(
        string? Output,
        double DurationSeconds,
        int Frames,
        int VideoStreams,
        int AudioStreams,
        int SubtitleStreams);
}
