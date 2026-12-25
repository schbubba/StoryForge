using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Runs the Playwright PDF worker in a separate process tree with a cleared
/// environment, isolated temporary directory, wall-clock timeout, output cap
/// and process-tree memory cap. The worker gets only input/output paths in its
/// private directory; it never receives application configuration or secrets.
/// </summary>
internal sealed class ProcessPdfTransport : IPdfRenderTransport
{
    private const long MaxJobBytes = 128L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static readonly string[] InheritedEnvironmentVariables =
    [
        "PATH",
        "Path",
        "SystemRoot",
        "SYSTEMROOT",
        "WINDIR",
        "HOME",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "DOTNET_ROOT",
        "DOTNET_HOST_PATH",
        "LANG",
        "LC_ALL",
        "LANGUAGE",
        "FONTCONFIG_PATH",
        "FONTCONFIG_FILE",
        "XDG_RUNTIME_DIR",
        "XDG_DATA_HOME",
        "XDG_CONFIG_HOME",
        "XDG_CACHE_HOME",
    ];

    private readonly string? _dataDirectory;
    private readonly string? _appDirectory;
    private readonly long _memoryLimitBytes;
    private readonly TimeSpan _monitorInterval;

    public ProcessPdfTransport(string? dataDirectory = null)
        : this(
            dataDirectory,
            appDirectory: null,
            memoryLimitBytes: ReportingLimits.MaxPdfWorkerMemoryBytes,
            monitorInterval: TimeSpan.FromMilliseconds(100))
    {
    }

    internal ProcessPdfTransport(
        string? dataDirectory,
        string? appDirectory,
        long memoryLimitBytes,
        TimeSpan? monitorInterval = null)
    {
        _dataDirectory = dataDirectory;
        _appDirectory = appDirectory;
        _memoryLimitBytes = memoryLimitBytes > 0
            ? memoryLimitBytes
            : ReportingLimits.MaxPdfWorkerMemoryBytes;
        _monitorInterval = monitorInterval ?? TimeSpan.FromMilliseconds(100);
    }

    public byte[] Render(
        PdfRenderJob job,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveTimeout = timeout > TimeSpan.Zero
            && timeout <= TimeSpan.FromSeconds(ReportingLimits.RenderTimeoutSeconds)
            ? timeout
            : TimeSpan.FromSeconds(ReportingLimits.RenderTimeoutSeconds);

        var tempRoot = Path.Combine(
            string.IsNullOrWhiteSpace(_dataDirectory)
                ? Path.GetTempPath()
                : Path.Combine(_dataDirectory!, "tmp"),
            "reporting-pdf");
        var workDirectory = Path.Combine(
            tempRoot,
            Guid.NewGuid().ToString("N"));
        var inputPath = Path.Combine(workDirectory, "job.json");
        var outputPath = Path.Combine(workDirectory, "output.pdf");
        try
        {
            Directory.CreateDirectory(workDirectory);
            var payload = JsonSerializer.SerializeToUtf8Bytes(job, JsonOptions);
            if (payload.Length > MaxJobBytes)
            {
                throw new ReportingValidationException(
                    "The PDF render job exceeds the input cap.",
                    ReportingErrorCodes.RendererFailed);
            }

            File.WriteAllBytes(inputPath, payload);

            using var process = new Process
            {
                StartInfo = CreateStartInfo(workDirectory, inputPath, outputPath),
            };
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            try
            {
                if (!process.Start())
                {
                    throw Failure();
                }
            }
            catch (Exception exception) when (exception is Win32Exception
                or InvalidOperationException
                or IOException)
            {
                throw Failure();
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var stopwatch = Stopwatch.StartNew();
            while (!process.WaitForExit((int)_monitorInterval.TotalMilliseconds))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    KillTree(process);
                    throw new OperationCanceledException(cancellationToken);
                }

                if (stopwatch.Elapsed >= effectiveTimeout)
                {
                    KillTree(process);
                    throw new ReportingValidationException(
                        "The report renderer timed out.",
                        ReportingErrorCodes.RendererTimeout);
                }

                if (ProcessTreeMemory.Measure(process.Id) > _memoryLimitBytes)
                {
                    KillTree(process);
                    throw new ReportingValidationException(
                        "The report renderer exceeded its memory limit.",
                        ReportingErrorCodes.RendererMemoryLimit);
                }
            }

            process.WaitForExit();
            if (process.ExitCode != 0 || !File.Exists(outputPath))
            {
                throw Failure();
            }

            var length = new FileInfo(outputPath).Length;
            if (length <= 0 || length > ReportingLimits.MaxOutputBytes)
            {
                throw new ReportingValidationException(
                    "Rendered output exceeds the output cap.",
                    "report.limit.exceeded");
            }

            return File.ReadAllBytes(outputPath);
        }
        catch (ReportingException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            throw Failure();
        }
        finally
        {
            TryDeleteDirectory(workDirectory);
        }
    }

    private ProcessStartInfo CreateStartInfo(
        string workDirectory,
        string inputPath,
        string outputPath)
    {
        var baseDirectory = _appDirectory ?? AppContext.BaseDirectory;
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workDirectory,
        };
        var executableName = OperatingSystem.IsWindows()
            ? "StoryForge.App.exe"
            : "StoryForge.App";
        var appHost = Path.Combine(baseDirectory, executableName);
        var assembly = Path.Combine(baseDirectory, "StoryForge.App.dll");
        if (File.Exists(appHost))
        {
            startInfo.FileName = appHost;
        }
        else if (File.Exists(assembly))
        {
            var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            startInfo.FileName = !string.IsNullOrWhiteSpace(dotnetHost)
                && File.Exists(dotnetHost)
                ? dotnetHost
                : "dotnet";
            startInfo.ArgumentList.Add(assembly);
        }
        else
        {
            throw Failure();
        }

        startInfo.ArgumentList.Add("reporting-pdf-worker");
        startInfo.ArgumentList.Add("--input");
        startInfo.ArgumentList.Add(inputPath);
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(outputPath);

        startInfo.Environment.Clear();
        foreach (var name in InheritedEnvironmentVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                startInfo.Environment[name] = value;
            }
        }

        startInfo.Environment["TMP"] = workDirectory;
        startInfo.Environment["TEMP"] = workDirectory;
        startInfo.Environment["TMPDIR"] = workDirectory;
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        var packagedBrowsers = Path.Combine(baseDirectory, "playwright-browsers");
        if (Directory.Exists(packagedBrowsers))
        {
            startInfo.Environment["PLAYWRIGHT_BROWSERS_PATH"] = packagedBrowsers;
        }
        else
        {
            var externalBrowsers = Environment.GetEnvironmentVariable(
                "PLAYWRIGHT_BROWSERS_PATH");
            if (!string.IsNullOrWhiteSpace(externalBrowsers))
            {
                startInfo.Environment["PLAYWRIGHT_BROWSERS_PATH"] = externalBrowsers;
            }
        }

        return startInfo;
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or NotSupportedException
            or Win32Exception)
        {
        }

        try
        {
            process.WaitForExit(5000);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or Win32Exception)
        {
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }
    }

    private static ReportingValidationException Failure() =>
        new(
            "The PDF renderer failed.",
            ReportingErrorCodes.RendererFailed);
}
