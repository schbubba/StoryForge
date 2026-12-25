using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Measures the combined memory of a process and its descendants. Windows sums
/// working-set bytes with a Toolhelp snapshot; Linux sums proportional set size
/// (PSS) from /proc/.../smaps_rollup with a resident fallback, so shared
/// Chromium pages are counted once across the process tree. Unsupported or
/// transiently vanishing processes count as zero so monitoring never crashes
/// the host worker loop.
/// </summary>
internal static class ProcessTreeMemory
{
    public static long Measure(int rootPid)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return MeasureWindows(rootPid);
            }

            if (OperatingSystem.IsLinux())
            {
                return MeasureLinux(rootPid);
            }

            using var process = Process.GetProcessById(rootPid);
            return process.WorkingSet64;
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or System.ComponentModel.Win32Exception
            or IOException
            or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long MeasureWindows(int rootPid)
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snapshot == new IntPtr(-1))
        {
            return 0;
        }

        try
        {
            var entry = new ProcessEntry32
            {
                dwSize = (uint)Marshal.SizeOf<ProcessEntry32>(),
            };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    parents[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var total = 0L;
        foreach (var pid in TreePids(rootPid, parents))
        {
            total += WorkingSet(pid);
        }

        return total;
    }

    private static long MeasureLinux(int rootPid)
    {
        var parents = ReadLinuxParents();
        var total = 0L;
        foreach (var pid in TreePids(rootPid, parents))
        {
            total += ReadLinuxMemory(pid);
        }

        return total;
    }

    private static Dictionary<int, int> ReadLinuxParents()
    {
        var parents = new Dictionary<int, int>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            var name = Path.GetFileName(directory);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            try
            {
                var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                var closeParen = stat.LastIndexOf(')');
                if (closeParen < 0)
                {
                    continue;
                }

                var tail = stat[(closeParen + 1)..].Split(
                    ' ',
                    StringSplitOptions.RemoveEmptyEntries);
                if (tail.Length < 2
                    || !int.TryParse(
                        tail[1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var parent))
                {
                    continue;
                }

                parents[pid] = parent;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
            {
                // The process exited while /proc was being read.
            }
        }

        return parents;
    }

    private static long ReadLinuxMemory(int pid)
    {
        var directory = Path.Combine(
            "/proc",
            pid.ToString(CultureInfo.InvariantCulture));
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(directory, "smaps_rollup")))
            {
                if (!line.StartsWith("Pss:", StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2
                    && long.TryParse(
                        parts[1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var kilobytes)
                    && kilobytes >= 0)
                {
                    return kilobytes * 1024;
                }
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            // Fall back to resident pages when smaps_rollup is unavailable.
        }

        try
        {
            var statm = File.ReadAllText(Path.Combine(directory, "statm"))
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (statm.Length >= 2
                && long.TryParse(
                    statm[1],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var pages)
                && pages >= 0)
            {
                return pages * Environment.SystemPageSize;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            // The process exited while /proc was being read.
        }

        return 0;
    }

    private static long WorkingSet(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WorkingSet64;
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    private static List<int> TreePids(int rootPid, IReadOnlyDictionary<int, int> parents)
    {
        var children = new Dictionary<int, List<int>>();
        foreach (var pair in parents)
        {
            if (pair.Key == pair.Value)
            {
                continue;
            }

            if (!children.TryGetValue(pair.Value, out var list))
            {
                list = [];
                children[pair.Value] = list;
            }

            list.Add(pair.Key);
        }

        var result = new List<int>();
        var queue = new Queue<int>();
        var visited = new HashSet<int>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!visited.Add(pid))
            {
                continue;
            }

            result.Add(pid);
            if (children.TryGetValue(pid, out var list))
            {
                foreach (var child in list)
                {
                    queue.Enqueue(child);
                }
            }
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
