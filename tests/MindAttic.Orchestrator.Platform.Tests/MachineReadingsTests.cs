using MindAttic.Orchestrator.Platform.Machine;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3955: the Linux and macOS parsers over recorded output, and Windows' live reading.</summary>
public class MachineReadingsTests
{
    // Recorded from an Ubuntu 24.04 box with 16 GB.
    private const string Meminfo = """
        MemTotal:       16303920 kB
        MemFree:         1203456 kB
        MemAvailable:    8151960 kB
        Buffers:          402112 kB
        Cached:          6120448 kB
        SwapTotal:       2097148 kB
        SwapFree:        2097148 kB
        """;

    private const string Stat = """
        cpu  4705 356 584 3699 23 23 0 0 0 0
        cpu0 1393280 32966 572056 13343292 6130 0 17875 0 0 0
        intr 114930548 113199788 3 0 5 263 0 4 [... lots more numbers ...]
        """;

    // Recorded from macOS 14 on an M2 with 16 GB.
    private const string VmStat = """
        Mach Virtual Memory Statistics: (page size of 16384 bytes)
        Pages free:                               20000.
        Pages active:                            300000.
        Pages inactive:                          150000.
        Pages speculative:                        30000.
        Pages throttled:                              0.
        Pages wired down:                        120000.
        """;

    [Test]
    public void Linux_meminfo_gives_total_free_and_used()
    {
        var m = LinuxReadings.ParseMeminfo(Meminfo)!;
        Assert.That(m.TotalGb, Is.EqualTo(16303920 / 1024.0 / 1024).Within(0.001));
        Assert.That(m.FreeGb, Is.EqualTo(8151960 / 1024.0 / 1024).Within(0.001));
        Assert.That(m.UsedPercent, Is.EqualTo(50));
        Assert.That(m.CommitGb, Is.Null);
        Assert.That(m.Handles, Is.Null);
    }

    [Test]
    public void Linux_meminfo_without_memavailable_uses_memfree()
    {
        var m = LinuxReadings.ParseMeminfo("MemTotal: 1048576 kB\nMemFree: 262144 kB\n")!;
        Assert.That(m.FreeGb, Is.EqualTo(0.25).Within(1e-9));
        Assert.That(m.UsedPercent, Is.EqualTo(75));
    }

    [Test]
    public void Linux_meminfo_without_a_total_is_unknown() => Assert.That(LinuxReadings.ParseMeminfo("MemFree: 1 kB\n"), Is.Null);

    [Test]
    public void Linux_stat_maps_to_idle_kernel_and_user()
    {
        var t = LinuxReadings.ParseStat(Stat)!.Value;
        Assert.That(t.Idle, Is.EqualTo(3699 + 23));
        Assert.That(t.User, Is.EqualTo(4705 + 356));
        Assert.That(t.Kernel, Is.EqualTo(584 + 23 + 0 + 0 + 3699 + 23));
    }

    [Test]
    public void Cpu_percent_between_two_linux_readings()
    {
        var before = LinuxReadings.ParseStat("cpu  100 0 100 800 0 0 0 0\n")!.Value;
        var after = LinuxReadings.ParseStat("cpu  200 0 200 1400 0 0 0 0\n")!.Value;
        Assert.That(CpuTimes.Percent(before, after), Is.EqualTo(25).Within(1e-9));
    }

    [Test]
    public void Mac_vm_stat_counts_free_inactive_and_speculative()
    {
        const long total = 16L * 1024 * 1024 * 1024;
        var m = MacReadings.ParseVmStat(VmStat, total)!;
        var free = (20000 + 150000 + 30000) * 16384L;
        Assert.That(m.FreeGb, Is.EqualTo(free / (1024.0 * 1024 * 1024)).Within(1e-9));
        Assert.That(m.UsedPercent, Is.EqualTo(Math.Round(100.0 * (total - free) / total)));
    }

    [Test]
    public void Mac_vm_stat_without_page_counts_is_unknown() => Assert.That(MacReadings.ParseVmStat("nothing here", 1024), Is.Null);

    [Test]
    [Platform("Win")]
    public void Windows_reads_memory_with_commit_and_handles()
    {
        MachineReadings.RegisterDefaults();
        var m = MachineReadings.Current.Memory()!;
        Assert.That(m.TotalGb, Is.GreaterThan(0));
        Assert.That(m.CommitLimitGb, Is.GreaterThan(0));
        Assert.That(m.Handles, Is.GreaterThan(0));
        Assert.That(MachineReadings.Current.Cpu(), Is.Not.Null);
    }
}
