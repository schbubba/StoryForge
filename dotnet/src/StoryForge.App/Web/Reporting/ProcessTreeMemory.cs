using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Measures the combined resident working set of a process and its descendants.
/// Windows uses a Toolhelp snapshot; Linux reads /proc. Unsupported or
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

        return SumTree(rootPid, parents);
    }

    private static long MeasureLinux(int rootPid)
    {
        var parents = new Dictionary<int, int>();
        var pageSize = Environment.SystemPageSize;
        var resident = new Dictionary<int, long>();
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
                    || !int.TryParse(tail[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent))
                {
                    continue;
                }

                parents[pid] = parent;
                var statm = File.ReadAllText(Path.Combine(directory, "statm"))
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (statm.Length >= 2
                    && long.TryParse(statm[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pages))
                {
                    resident[pid] = pages * pageSize;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
            {
                // The process exited while /proc was being read.
            }
        }

        return SumTree(rootPid, parents, resident);
    }

    private static long SumTree(
        int rootPid,
        IReadOnlyDictionary<int, int> parents,
        IReadOnlyDictionary<int, long>? knownResident = null)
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

        var queue = new Queue<int>();
        var visited = new HashSet<int>();
        queue.Enqueue(rootPid);
        var total = 0L;
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!visited.Add(pid))
            {
                continue;
            }

            if (knownResident is not null)
            {
                if (knownResident.TryGetValue(pid, out var bytes))
                {
                    total += bytes;
                }
            }
            else
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    total += process.WorkingSet64;
                }
                catch (Exception exception) when (exception is ArgumentException
                    or InvalidOperationException
                    or System.ComponentModel.Win32Exception)
                {
                }
            }

            if (children.TryGetValue(pid, out var list))
            {
                foreach (var child in list)
                {
                    queue.Enqueue(child);
                }
            }
        }

        return total;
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
