using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Finds Python interpreters that can import the modules the tests need.</summary>
internal static class TestPython
{
    private static readonly ConcurrentDictionary<string, Lazy<string?>> Results =
        new(StringComparer.Ordinal);

    public static string? FindMcpPython() => Find("mcp", "mcp_types", "uvicorn", "httpx");

    public static string? FindCryptographyPython() => Find("cryptography");

    private static string? Find(params string[] modules)
    {
        var key = string.Join(",", modules.Order(StringComparer.Ordinal));
        return Results
            .GetOrAdd(key, _ => new Lazy<string?>(() => Probe(modules)))
            .Value;
    }

    private static string? Probe(string[] modules)
    {
        var repo = RepositoryRoot();
        var candidates = new List<string>();
        foreach (var variable in new[] { "STORYFORGE_TEST_PYTHON", "STORYFORGE__PYTHON" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } configured)
            {
                candidates.Add(configured);
            }
        }

        for (var directory = new DirectoryInfo(repo); directory is not null; directory = directory.Parent)
        {
            candidates.Add(Path.Combine(directory.FullName, ".venv", "Scripts", "python.exe"));
            candidates.Add(Path.Combine(directory.FullName, ".venv", "bin", "python"));
            candidates.Add(Path.Combine(directory.FullName, ".venv", "bin", "python3"));
        }

        candidates.Add("python");
        candidates.Add("python3");
        var probeScript = $"import sys, {string.Join(", ", modules)}; print(sys.executable)";
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if ((candidate.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    || candidate.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                && !File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var probe = new ProcessStartInfo(candidate)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                probe.ArgumentList.Add("-c");
                probe.ArgumentList.Add(probeScript);
                using var process = Process.Start(probe);
                if (process is null)
                {
                    continue;
                }

                if (!process.WaitForExit(10000))
                {
                    process.Kill(entireProcessTree: true);
                    continue;
                }

                if (process.ExitCode != 0)
                {
                    continue;
                }

                var executable = process.StandardOutput.ReadToEnd().Trim();
                if (executable.Length > 0 && File.Exists(executable))
                {
                    return executable;
                }
            }
            catch (Exception exception) when (
                exception is Win32Exception or InvalidOperationException)
            {
                // Try the next interpreter.
            }
        }

        return null;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
