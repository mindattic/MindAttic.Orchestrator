using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using MindAttic.Orchestrator.Activity;
using Serilog;

namespace MindAttic.Orchestrator.Wpf.Services;

/// <summary>
/// WPF composition faults on the UI thread (M.ORCH-T2977): an <see cref="OutOfMemoryException"/> or
/// <c>UCEERR_RENDERTHREADFAILURE</c> from <c>DUCE.Channel.SyncFlush</c> when the render thread can't get memory, which on
/// 12-04 came with the machine's commit charge at 95-98%. Once the render thread has failed, every window move or resize
/// throws again, so a burst is hundreds of the same exception. The first of a burst is logged in full with the commit
/// charge, this process's memory and its GPU memory; the rest are counted and summed up at most once per
/// <see cref="SummaryEvery"/>, and only the first asks for a session-restore write.
/// </summary>
public sealed class RenderFaults
{
    private static readonly ILogger Log = OrchestratorLog.For("Dashboard");

    /// <summary>The HRESULT of <c>UCEERR_RENDERTHREADFAILURE</c>.</summary>
    public const int RenderThreadFailure = unchecked((int)0x88980406);

    /// <summary>A quiet gap this long ends a burst: the next fault starts a new one and is logged in full again.</summary>
    public static readonly TimeSpan BurstGap = TimeSpan.FromMinutes(5);

    /// <summary>How often, inside a burst, the faults counted since the last line are said.</summary>
    public static readonly TimeSpan SummaryEvery = TimeSpan.FromSeconds(30);

    private readonly Func<DateTimeOffset> clock;
    private DateTimeOffset? lastFault, lastLine;
    private int unsaid, inBurst;

    /// <summary>Times faults with <paramref name="clock"/> (now, by default).</summary>
    public RenderFaults(Func<DateTimeOffset>? clock = null) => this.clock = clock ?? (() => DateTimeOffset.UtcNow);

    /// <summary>What to do with one fault.</summary>
    public enum Step { FirstOfBurst, Summary, Counted }

    /// <summary>Whether <paramref name="ex"/> is a render-thread fault from WPF's composition: an out-of-memory or render-thread
    /// failure raised in <c>System.Windows.Media</c> (or one wrapping it).</summary>
    public static bool IsRenderFault(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            var composition = e.StackTrace?.Contains("System.Windows.Media.", StringComparison.Ordinal) == true;
            if (composition && (e is OutOfMemoryException || e is COMException { HResult: RenderThreadFailure })) return true;
        }
        return false;
    }

    /// <summary>Counts one fault and says what to do with it; <paramref name="count"/> is how many faults the burst has had
    /// (for a summary, how many since the last line).</summary>
    public Step Note(out int count)
    {
        var now = clock();
        var fresh = lastFault is not { } last || now - last >= BurstGap;
        lastFault = now;
        if (fresh)
        {
            (inBurst, unsaid, lastLine) = (1, 0, now);
            count = 1;
            return Step.FirstOfBurst;
        }
        inBurst++;
        unsaid++;
        if (now - lastLine >= SummaryEvery)
        {
            count = unsaid;
            (unsaid, lastLine) = (0, now);
            return Step.Summary;
        }
        count = inBurst;
        return Step.Counted;
    }

    /// <summary>Logs <paramref name="ex"/> as <see cref="Note"/> says: in full with a memory snapshot for a burst's first,
    /// a count line for a summary, nothing else for the rest. True when it was a burst's first.</summary>
    public bool Contain(Exception ex)
    {
        switch (Note(out var count))
        {
            case Step.FirstOfBurst:
                Log.Error(ex, "Dashboard render thread failed (contained, repeats folded): {Memory:l}", MemoryNow());
                _ = Task.Run(() => Log.Warning("Dashboard render thread failure, GPU memory: {Gpu:l}", GpuNow()));
                return true;
            case Step.Summary:
                Log.Warning("Dashboard render thread failure: {Count} more since the last line ({Memory:l})", count, MemoryNow());
                return false;
            default:
                return false;
        }
    }

    /// <summary>The machine's commit charge and free RAM, and this process's private bytes and working set.</summary>
    internal static string MemoryNow()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            var mine = $"Desktop private {self.PrivateMemorySize64 / (1024 * 1024)} MB, working set {self.WorkingSet64 / (1024 * 1024)} MB";
            return MachineHealth.Memory() is { } m
                ? $"commit {m.CommitPercent:0.0}%, {m.FreeGb:0.00} GB RAM free; {mine}"
                : $"commit unknown; {mine}";
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return $"memory unread: {e.Message}"; }
    }

    /// <summary>This process's dedicated and shared GPU memory and each adapter's, from the GPU performance counters.</summary>
    internal static string GpuNow()
    {
        try
        {
            var pid = Environment.ProcessId;
            ulong dedicated = 0, shared = 0;
            using (var mine = new ManagementObjectSearcher(
                $"SELECT DedicatedUsage, SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory WHERE Name LIKE 'pid_{pid}_%'"))
                foreach (var row in mine.Get())
                    using (row)
                    {
                        dedicated += Convert.ToUInt64(row["DedicatedUsage"]);
                        shared += Convert.ToUInt64(row["SharedUsage"]);
                    }
            var adapters = new List<string>();
            using (var all = new ManagementObjectSearcher(
                "SELECT DedicatedUsage, SharedUsage, TotalCommitted FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory"))
                foreach (var row in all.Get())
                    using (row)
                        adapters.Add($"dedicated {Mb(row["DedicatedUsage"])} MB, shared {Mb(row["SharedUsage"])} MB, committed {Mb(row["TotalCommitted"])} MB");
            return $"Desktop dedicated {dedicated / (1024 * 1024)} MB, shared {shared / (1024 * 1024)} MB; adapters: "
                + (adapters.Count == 0 ? "none read" : string.Join("; ", adapters));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return $"unread: {e.Message}"; }
    }

    private static ulong Mb(object? bytes) => Convert.ToUInt64(bytes) / (1024 * 1024);
}
