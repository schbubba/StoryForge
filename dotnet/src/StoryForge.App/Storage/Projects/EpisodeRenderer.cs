using System.Diagnostics;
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
        try
        {
            using var process = Process.Start(start)
                ?? throw new EpisodeRenderException("The Python renderer did not start.");
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            stderr = await errorTask.ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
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

        return OperatingSystem.IsWindows() ? "python" : "python3";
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
