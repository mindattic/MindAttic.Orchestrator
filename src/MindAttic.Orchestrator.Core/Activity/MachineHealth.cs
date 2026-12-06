using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MindAttic.Orchestrator.Activity;

/// <summary>How worried a machine reading should make the user.</summary>
public enum HealthLevel
{
    /// <summary>Within its limits.</summary>
    Ok,
    /// <summary>Approaching a limit; worth a look.</summary>
    Warn,
    /// <summary>Past a limit; needs action now.</summary>
    Danger,
}

/// <summary>One process holding a lot of kernel handles.</summary>
public sealed record HandleHog(int Pid, string Name, int Handles);

/// <summary>One process using a lot of memory (private bytes).</summary>
public sealed record MemoryHog(int Pid, string Name, double Gb);

/// <summary>A snapshot of what runs a desktop out of resources before it freezes.</summary>
public sealed record HealthSample(long TotalHandles, double CommitPercent, double FreeRamGb, IReadOnlyList<HandleHog> Top)
{
    /// <summary>The processes using the most memory, for when memory is what's short.</summary>
    public IReadOnlyList<MemoryHog> TopMemory { get; init; } = [];

    /// <summary>Memory every Claude process holds together (the agents are usually what fills commit).</summary>
    public double ClaudeGb { get; init; }

    /// <summary>The worst offenders for <paramref name="why"/>: by memory when memory is short, else by handles.</summary>
    public string Offenders(string? why) =>
        why is not null && (why.Contains("memory", StringComparison.Ordinal) || why.Contains("RAM", StringComparison.Ordinal)) && TopMemory.Count > 0
            ? "most memory: " + string.Join(", ", TopMemory.Select(m => $"{m.Name} {m.Gb:0.0} GB")) + (ClaudeGb > 0 ? $"; Claude processes {ClaudeGb:0.0} GB in all" : "")
            : "most handles: " + string.Join(", ", Top.Select(h => $"{h.Name} {h.Handles:N0}"));
}

/// <summary>
/// Watches the machine the agents run on. Found live: two orphaned <c>find /</c> searches held 660k handles and the
/// desktop froze while CPU sat idle, so CPU says nothing; kernel handles, commit charge and free RAM do. Past the warn
/// line, and again past the danger line, you're alerted with the worst offenders. Nothing is held for it: <c>orchestrator
/// next</c>, which /allocate CLIs use, never reads it (M.ORCH-T357), and heavy load is the point. Nothing is killed
/// for it either (the <see cref="Sessions.ProcessReaper"/> kills runaway agent-spawned processes on its own rules).
/// M.ORCH-T374 looked for a crash a hold would have prevented and found none. The 660k-handle freeze is the only wedge
/// on record, and its cause is stopped at the source (the pace gate refuses whole-drive searches, the reaper kills
/// orphaned and runaway tool processes); no handle warning has fired since. Commit hit 97-100% often under full load
/// (lghub_agent and GTFO held most of it) and no agent tool call or Claude CLI failed for memory.
/// <para>Running out of RAM is now held for, by <see cref="MemoryGuard"/> (M.ORCH-T1494), not here: it filled the system-managed
/// pagefile until the disk was full and only a hard restart recovered. These alerts stay as they were.</para>
/// </summary>
public static partial class MachineHealth
{
    /// <summary>Handle counts that are normal for the kernel itself, not a leak.</summary>
    private static readonly HashSet<int> Exempt = [0, 4];

    /// <summary>Reads the machine now: total kernel handles and the three processes holding most, commit charge percent, free
    /// RAM (GB), the three biggest memory users and every Claude process's memory together.</summary>
    public static HealthSample Sample()
    {
        var hogs = new List<HandleHog>();
        var memory = new List<MemoryHog>();
        long total = 0;
        double claude = 0;
        const double Gb = 1024.0 * 1024 * 1024;
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    var h = p.HandleCount;
                    total += h;
                    if (Exempt.Contains(p.Id)) continue;
                    hogs.Add(new HandleHog(p.Id, p.ProcessName, h));
                    var gb = p.PrivateMemorySize64 / Gb;
                    memory.Add(new MemoryHog(p.Id, p.ProcessName, gb));
                    if (p.ProcessName.StartsWith("claude", StringComparison.OrdinalIgnoreCase)) claude += gb;
                }
                catch (InvalidOperationException) { } // exited while we looked
                catch (System.ComponentModel.Win32Exception) { } // another user's or a protected process
            }

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        var commit = 0.0;
        var freeGb = double.MaxValue;
        if (GlobalMemoryStatusEx(ref mem))
        {
            commit = mem.ullTotalPageFile == 0 ? 0 : 100.0 * (mem.ullTotalPageFile - mem.ullAvailPageFile) / mem.ullTotalPageFile;
            freeGb = mem.ullAvailPhys / (1024.0 * 1024 * 1024);
        }
        return new HealthSample(total, commit, freeGb, [.. hogs.OrderByDescending(x => x.Handles).Take(3)])
        {
            TopMemory = [.. memory.OrderByDescending(x => x.Gb).Take(3)], ClaudeGb = claude,
        };
    }

    /// <summary>
    /// How the machine is doing, and in a sentence why. Coming down from <paramref name="previous"/> it steps one level
    /// at a time and only once clear of the line by a margin (commit 5 points under it, 1 GB more free, a fifth fewer
    /// handles): found live, judged fresh every sample it flipped between danger and normal every 30-90s as agents came
    /// and went, and allocate refilled the moment it read normal.
    /// </summary>
    public static (HealthLevel Level, string? Why) Judge(HealthSample s, HealthLevel previous = HealthLevel.Ok)
    {
        var (level, why) = Raw(s, margin: false);
        if (level >= previous) return (level, why);
        var (held, heldWhy) = Raw(s, margin: true);
        var settled = (HealthLevel)Math.Max((int)level, Math.Max((int)held, (int)previous - 1));
        return settled == level ? (level, why) : (settled, heldWhy ?? why ?? $"recovering from {previous.ToString().ToLowerInvariant()}");
    }

    private static (HealthLevel Level, string? Why) Raw(HealthSample s, bool margin)
    {
        var (commitPad, freePad, handleShare) = margin ? (5.0, 1.0, 0.8) : (0.0, 0.0, 1.0);
        var top = s.Top.FirstOrDefault();
        var hog = top is null ? "" : $"{top.Name} (pid {top.Pid}) holds {top.Handles:N0} handles";
        var reasons = new List<string>();
        var level = HealthLevel.Ok;
        void Mark(HealthLevel l, string why) { if (l > level) level = l; reasons.Add(why); }

        if (top is not null && top.Handles >= 250_000 * handleShare) Mark(HealthLevel.Danger, hog);
        else if (top is not null && top.Handles >= 100_000 * handleShare) Mark(HealthLevel.Warn, hog);
        if (s.TotalHandles >= 1_500_000 * handleShare) Mark(HealthLevel.Warn, $"{s.TotalHandles:N0} handles open in all");
        if (s.CommitPercent >= 95 - commitPad) Mark(HealthLevel.Danger, $"memory commit at {s.CommitPercent:0}%");
        else if (s.CommitPercent >= 88 - commitPad) Mark(HealthLevel.Warn, $"memory commit at {s.CommitPercent:0}%");
        if (s.FreeRamGb < 0.75 + freePad) Mark(HealthLevel.Danger, $"{s.FreeRamGb:0.0} GB RAM free");
        else if (s.FreeRamGb < 2 + freePad) Mark(HealthLevel.Warn, $"{s.FreeRamGb:0.0} GB RAM free");

        return (level, reasons.Count == 0 ? null : string.Join("; ", reasons));
    }

    /// <summary>Free physical RAM (GB) and commit charge (% of the commit limit) alone, without walking every process:
    /// cheap enough for <see cref="MemoryGuard"/> to read every few seconds. Null when Windows can't say.</summary>
    public static (double FreeGb, double CommitPercent, double UsedPercent)? Memory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem)) return null;
        var commit = mem.ullTotalPageFile == 0 ? 0 : 100.0 * (mem.ullTotalPageFile - mem.ullAvailPageFile) / mem.ullTotalPageFile;
        return (mem.ullAvailPhys / (1024.0 * 1024 * 1024), commit, mem.dwMemoryLoad);
    }

    /// <summary>Free and in-use physical RAM, commit charge and the commit limit (GB), and every kernel handle open on the machine,
    /// from one GetPerformanceInfo call (M.ORCH-T3155): no process walk, cheap enough to read every few seconds. Null when Windows
    /// can't say.</summary>
    public static (double FreeGb, double UsedPercent, double CommitGb, double CommitLimitGb, long Handles)? Performance()
    {
        var info = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (!GetPerformanceInfo(ref info, info.cb)) return null;
        const double Gb = 1024.0 * 1024 * 1024;
        var page = (double)info.PageSize;
        var total = (double)info.PhysicalTotal;
        var avail = (double)info.PhysicalAvailable;
        var used = total <= 0 ? 100 : Math.Round(100.0 * (total - avail) / total);
        return (avail * page / Gb, used, info.CommitTotal * page / Gb, info.CommitLimit * page / Gb, info.HandleCount);
    }

    /// <summary>The system's paged pool in MB (the kernel's pageable allocations), from one GetPerformanceInfo call. Null when
    /// Windows can't say.</summary>
    public static long? PagedPoolMb()
    {
        var info = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (!GetPerformanceInfo(ref info, info.cb)) return null;
        return (long)Math.Round((double)info.KernelPaged * info.PageSize / (1024.0 * 1024));
    }

    /// <summary>Physical RAM in use, as Windows itself reports it (dwMemoryLoad): the percent of total physical memory
    /// that's not free, for the dashboard's menu bar (M.ORCH-T1499). Null when Windows can't say.</summary>
    public static double? RamUtilizationPercent()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref mem) ? mem.dwMemoryLoad : null;
    }

    /// <summary>Physical RAM in use (dwMemoryLoad, as <see cref="RamUtilizationPercent"/>) and free (ullAvailPhys, GB) from one
    /// read, for the dashboard's Resources RAM row (M.ORCH-T2686). Null when Windows can't say.</summary>
    public static (double UsedPercent, double FreeGb)? Ram()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref mem) ? (mem.dwMemoryLoad, mem.ullAvailPhys / (1024.0 * 1024 * 1024)) : null;
    }

    /// <summary>Installed physical RAM in GB, as Windows reports it: the denominator for a per-process figure's own
    /// percent-of-total (M.ORCH-T1876, a CLI/Launcher tab's RAM tooltip). Null when Windows can't say.</summary>
    public static double? TotalPhysGb()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref mem) ? mem.ullTotalPhys / (1024.0 * 1024 * 1024) : null;
    }

    /// <summary>
    /// Whether a pagefile may grow without limit, from the Memory Management <c>PagingFiles</c> registry entries
    /// ("C:\pagefile.sys 16384 16384" is fixed; "?:\pagefile.sys" or sizes "0 0" are system-managed). An unbounded pagefile
    /// grows until the disk is full once RAM runs out (M.ORCH-T1493); set-pagefile.ps1 fixes its size.
    /// </summary>
    public static bool PagefileUnbounded(IEnumerable<string> pagingFiles)
    {
        foreach (var entry in pagingFiles)
        {
            var parts = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts[0].StartsWith("?:", StringComparison.Ordinal)) return true;
            if (parts.Length < 3 || !long.TryParse(parts[2], out var max) || max <= 0) return true;
        }
        return false;
    }

    /// <summary><see cref="PagefileUnbounded(IEnumerable{string})"/> for this machine; false when it can't be read.</summary>
    public static bool PagefileUnbounded()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            return key?.GetValue("PagingFiles") is string[] files && PagefileUnbounded(files);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPerformanceInfo(ref PERFORMANCE_INFORMATION info, uint size);
}
