using System.Globalization;

namespace MindAttic.Orchestrator.Platform.Machine;

/// <summary>This machine's memory at one moment (M.ORCH-T3955). Commit charge, its limit and the kernel handle count exist only on
/// Windows; elsewhere they are null, read as unknown, and the memory guard judges by free RAM alone.</summary>
public sealed record MachineMemory(double TotalGb, double FreeGb, double UsedPercent, double? CommitGb = null, double? CommitLimitGb = null, long? Handles = null);

/// <summary>Processor times since boot, in any one unit per OS (100 ns ticks on Windows, clock ticks on Linux): idle, kernel
/// (which includes idle, as Windows' GetSystemTimes reports it) and user.</summary>
public readonly record struct CpuTimes(long Idle, long Kernel, long User)
{
    /// <summary>The CPU load between two readings, 0 to 100; null when no time passed between them.</summary>
    public static double? Percent(CpuTimes before, CpuTimes after)
    {
        var total = after.Kernel - before.Kernel + (after.User - before.User);
        if (total <= 0) return null;
        var busy = total - (after.Idle - before.Idle);
        return Math.Clamp(100.0 * busy / total, 0, 100);
    }
}

/// <summary>
/// Free RAM, RAM in use, commit charge and CPU times per OS (M.ORCH-T3955; docs/electron/cross-platform.md, section Plan):
/// Windows' kernel32 calls, Linux's <c>/proc/meminfo</c> and <c>/proc/stat</c>, macOS's <c>vm_stat</c> and <c>hw.memsize</c>.
/// Every read is cheap enough for the memory guard to make every few seconds, and returns null rather than throwing.
/// </summary>
public interface IMachineReadings
{
    MachineMemory? Memory();

    CpuTimes? Cpu();
}

/// <summary>This OS's <see cref="IMachineReadings"/>.</summary>
public static class MachineReadings
{
    static MachineReadings() => RegisterDefaults();

    public static IMachineReadings Current => Platform.Get<IMachineReadings>();

    internal static void RegisterDefaults()
    {
        if (OperatingSystem.IsWindows()) Platform.Register<IMachineReadings>(OsKind.Windows, CreateWindows);
        Platform.Register<IMachineReadings>(OsKind.Linux, () => new LinuxReadings());
        Platform.Register<IMachineReadings>(OsKind.MacOs, () => new MacReadings());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IMachineReadings CreateWindows() => new WindowsReadings();

    internal const double Gb = 1024.0 * 1024 * 1024;
}

/// <summary>Linux: <c>/proc/meminfo</c> (MemTotal, MemAvailable) and the first line of <c>/proc/stat</c>.</summary>
public sealed class LinuxReadings(string procRoot = "/proc") : IMachineReadings
{
    public MachineMemory? Memory()
    {
        try { return ParseMeminfo(File.ReadAllText(Path.Combine(procRoot, "meminfo"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public CpuTimes? Cpu()
    {
        try { return ParseStat(File.ReadAllText(Path.Combine(procRoot, "stat"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>MemTotal and MemAvailable (kB) from <c>/proc/meminfo</c>; MemFree when an old kernel has no MemAvailable. Null when
    /// MemTotal is missing.</summary>
    public static MachineMemory? ParseMeminfo(string text)
    {
        long? total = null, available = null, free = null;
        foreach (var line in text.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var value = line[(colon + 1)..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb)) continue;
            switch (line[..colon])
            {
                case "MemTotal": total = kb; break;
                case "MemAvailable": available = kb; break;
                case "MemFree": free = kb; break;
            }
        }
        if (total is not > 0) return null;
        var avail = available ?? free ?? 0;
        return new MachineMemory(total.Value * 1024 / MachineReadings.Gb, avail * 1024 / MachineReadings.Gb,
            Math.Round(100.0 * (total.Value - avail) / total.Value));
    }

    /// <summary>The aggregate <c>cpu</c> line of <c>/proc/stat</c> (user nice system idle iowait irq softirq steal) as Windows-shaped
    /// times: idle is idle + iowait, user is user + nice, kernel is the rest plus idle.</summary>
    public static CpuTimes? ParseStat(string text)
    {
        var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
        if (line is null) return null;
        var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
        if (f.Length < 4) return null;
        long At(int i) => i < f.Length ? f[i] : 0;
        var idle = At(3) + At(4);
        var user = At(0) + At(1);
        var system = At(2) + At(5) + At(6) + At(7);
        return new CpuTimes(idle, system + idle, user);
    }
}

/// <summary>macOS: <c>sysctl -n hw.memsize</c> once, and <c>vm_stat</c> for free pages (free + inactive + speculative, what the
/// system can hand out without paging). CPU times need <c>host_processor_info</c> and read as unknown for now.</summary>
public sealed class MacReadings : IMachineReadings
{
    private long? memsize;

    public MachineMemory? Memory()
    {
        memsize ??= long.TryParse(Run("/usr/sbin/sysctl", "-n hw.memsize"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : null;
        return memsize is { } total && Run("/usr/bin/vm_stat", "") is { } text ? ParseVmStat(text, total) : null;
    }

    public CpuTimes? Cpu() => null;

    /// <summary>Free bytes from <c>vm_stat</c>'s page size and its free, inactive and speculative page counts.</summary>
    public static MachineMemory? ParseVmStat(string text, long totalBytes)
    {
        if (totalBytes <= 0) return null;
        long pageSize = 4096, pages = 0;
        var any = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var size = System.Text.RegularExpressions.Regex.Match(line, @"page size of (\d+) bytes");
            if (size.Success) { pageSize = long.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture); continue; }
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon];
            if (key is not ("Pages free" or "Pages inactive" or "Pages speculative")) continue;
            if (long.TryParse(line[(colon + 1)..].Trim().TrimEnd('.'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) { pages += n; any = true; }
        }
        if (!any) return null;
        var free = Math.Min(pages * pageSize, totalBytes);
        return new MachineMemory(totalBytes / MachineReadings.Gb, free / MachineReadings.Gb, Math.Round(100.0 * (totalBytes - free) / totalBytes));
    }

    private static string? Run(string exe, string args)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args)
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            return p.WaitForExit(5000) && p.ExitCode == 0 ? output.Trim() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }
}
