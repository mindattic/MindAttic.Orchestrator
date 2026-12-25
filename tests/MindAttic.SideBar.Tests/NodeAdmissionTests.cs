using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T3155: one node admission verdict from free RAM, commit charge and kernel handles; commit is judged even while
/// the guard is dormant and with a system-managed pagefile, fits is the least of the three, and the guard's hysteresis is unchanged.</summary>
public sealed class NodeAdmissionTests
{
    private static readonly DateTime T0 = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private static readonly OrchestratorSettings S = new();

    /// <summary>A 64 GB machine with half its RAM used (the guard dormant), commit at <paramref name="commitPercent"/> of a
    /// 100 GB limit, and <paramref name="handles"/> kernel handles.</summary>
    private static MemoryReading Node(double commitPercent = 50, long handles = 200_000, bool counted = false, double free = 32, double used = 50) =>
        new(free, commitPercent, counted, UsedPercent: used, CommitGb: commitPercent, CommitLimitGb: 100, Handles: handles);

    [Test]
    public void Commit_past_its_line_holds_with_half_the_RAM_used()
    {
        Assert.That(Node().Dormant(S), Is.True, "the RAM guard is asleep at 50% used");
        Assert.That(NodeAdmission.Judge(Node(94), S).Level, Is.EqualTo(MemoryLevel.Ok), "under the line there's room: nothing holds");
        Assert.That(NodeAdmission.Judge(Node(95), S).Level, Is.EqualTo(MemoryLevel.Tight));
        Assert.That(NodeAdmission.Judge(Node(97), S).Level, Is.EqualTo(MemoryLevel.Critical));
        Assert.That(NodeAdmission.Judge(Node(99), S).Level, Is.EqualTo(MemoryLevel.Emergency));
        var held = NodeAdmission.Judge(Node(96, counted: true), S);
        Assert.That(held.Level, Is.EqualTo(MemoryLevel.Tight), "a fixed pagefile too");
        Assert.That(held.Fits, Is.Zero);
        Assert.That(held.Admits, Is.False);
        Assert.That(held.Why, Does.Contain("commit past 95%"));
        Assert.That(NodeAdmission.Judge(Node(96), S with { AdmissionCommitTightPercent = 97 }).Level, Is.EqualTo(MemoryLevel.Ok), "the line is a setting");
    }

    [Test]
    public void Under_the_percent_kept_free_nothing_new_starts_however_little_RAM_the_guard_starts_at()
    {
        // M.ORCH-T5722: 15% of 32 GB is 4.8 GB.
        static MemoryReading Of32(double free) => new(free, 50, false, UsedPercent: 100 - free / 0.32, TotalGb: 32);
        Assert.That(Of32(4.7).Dormant(S), Is.True, "85% used: the GB lines sleep");
        var held = NodeAdmission.Judge(Of32(4.7), S);
        Assert.That(held.Level, Is.EqualTo(MemoryLevel.Tight), "running work carries on");
        Assert.That(held.Admits, Is.False);
        Assert.That(held.Why, Does.Contain("free RAM under 15% (4.8 GB)"));
        Assert.That(NodeAdmission.Judge(Of32(4.9), S).Level, Is.EqualTo(MemoryLevel.Ok));
        Assert.That(NodeAdmission.Judge(Of32(5.4), S, margin: true).Level, Is.EqualTo(MemoryLevel.Tight), "it resumes at 17%");
        Assert.That(NodeAdmission.Judge(Of32(5.5), S, margin: true).Level, Is.EqualTo(MemoryLevel.Ok));
        Assert.That(NodeAdmission.RamFits(Of32(7), S), Is.EqualTo(2), "only as many as fit above it");
        Assert.That(NodeAdmission.Judge(Of32(4.7), S with { MemoryReservePercent = 0 }).Level, Is.EqualTo(MemoryLevel.Ok), "0 turns it off");
        Assert.That(NodeAdmission.Judge(Of32(4.7) with { TotalGb = 0 }, S).Level, Is.EqualTo(MemoryLevel.Ok), "an unknown total holds nothing");
    }

    [Test]
    public void Handles_past_their_line_hold()
    {
        Assert.That(NodeAdmission.Judge(Node(handles: 1_999_999), S).Level, Is.EqualTo(MemoryLevel.Ok));
        Assert.That(NodeAdmission.Judge(Node(handles: 2_000_000), S).Level, Is.EqualTo(MemoryLevel.Tight));
        Assert.That(NodeAdmission.Judge(Node(handles: 2_600_000), S).Level, Is.EqualTo(MemoryLevel.Critical));
        var worst = NodeAdmission.Judge(Node(handles: 3_000_000), S);
        Assert.That(worst.Level, Is.EqualTo(MemoryLevel.Emergency));
        Assert.That(worst.Why, Does.Contain("handles past 3,000,000"));
        Assert.That(NodeAdmission.Judge(Node(handles: 2_000_000), S with { AdmissionHandleTightCount = 5_000_000, AdmissionHandleCriticalCount = 6_000_000,
            AdmissionHandleEmergencyCount = 7_000_000 }).Level, Is.EqualTo(MemoryLevel.Ok), "the lines are settings");
        Assert.That(NodeAdmission.Judge(Node(handles: 0), S).Level, Is.EqualTo(MemoryLevel.Ok), "unknown handles hold nothing");
    }

    [Test]
    public void Fits_is_the_least_of_RAM_commit_and_handles()
    {
        // Awake (99% used): RAM (12 - 4) / 1 = 8; commit (95 - 90) / 1.5 = 3; handles (2,000,000 - 1,900,000) / 20,000 = 5.
        var r = Node(90, handles: 1_900_000, free: 12, used: 99);
        Assert.That(NodeAdmission.RamFits(r, S), Is.EqualTo(8));
        Assert.That(NodeAdmission.CommitFits(r, S), Is.EqualTo(3));
        Assert.That(NodeAdmission.HandleFits(r, S), Is.EqualTo(5));
        var v = NodeAdmission.Judge(r, S);
        Assert.That(v.Level, Is.EqualTo(MemoryLevel.Ok));
        Assert.That(v.Fits, Is.EqualTo(3));
        Assert.That(MemoryGuard.Fits(r, S), Is.EqualTo(3), "the guard delegates");
        Assert.That(NodeAdmission.Fits(r, S with { AdmissionPerSubagentCommitGb = 0.5, AdmissionPerSubagentHandles = 50_000 }), Is.EqualTo(2), "costs are settings: handles bind now");
        // Dormant: RAM doesn't cap; commit (95 - 50) / 1.5 = 30 does, under handles' (2,000,000 - 200,000) / 20,000 = 90.
        Assert.That(NodeAdmission.Fits(Node(), S), Is.EqualTo(30), "dormant RAM doesn't cap; the others still do");
        Assert.That(NodeAdmission.Fits(new MemoryReading(64, 0, false, UsedPercent: 10), S), Is.EqualTo(NodeAdmission.Unbounded), "nothing known, nothing capped");
    }

    [Test]
    public void The_guards_hysteresis_is_unchanged_for_commit_and_handles()
    {
        var g = new MemoryGuard();
        Assert.That(g.Step(MemoryLevel.Ok, Node(99), S, T0).Level, Is.EqualTo(MemoryLevel.Emergency), "straight to the worst");
        Assert.That(g.Step(MemoryLevel.Emergency, Node(50), S, T0.AddSeconds(5)).Level, Is.EqualTo(MemoryLevel.Emergency), "clear, but not for a minute yet");
        Assert.That(g.Step(MemoryLevel.Emergency, Node(50), S, T0.AddSeconds(66)).Level, Is.EqualTo(MemoryLevel.Critical), "one step down");
        Assert.That(g.Step(MemoryLevel.Critical, Node(50), S, T0.AddSeconds(100)).Level, Is.EqualTo(MemoryLevel.Critical), "each step waits its own minute");
        Assert.That(g.Step(MemoryLevel.Critical, Node(50), S, T0.AddSeconds(127)).Level, Is.EqualTo(MemoryLevel.Tight));
        Assert.That(g.Step(MemoryLevel.Tight, Node(50), S, T0.AddSeconds(188)).Level, Is.EqualTo(MemoryLevel.Ok));

        // Just under the commit line but inside its margin (95 - 5): still tight, however long it stays there.
        var h = new MemoryGuard();
        for (var i = 0; i < 5; i++)
            Assert.That(h.Step(MemoryLevel.Tight, Node(92), S, T0.AddMinutes(i)).Level, Is.EqualTo(MemoryLevel.Tight));
        // Handles under the line but inside their margin (2,000,000 - 100,000) hold too.
        for (var i = 0; i < 5; i++)
            Assert.That(h.Step(MemoryLevel.Tight, Node(50, handles: 1_950_000), S, T0.AddMinutes(10 + i)).Level, Is.EqualTo(MemoryLevel.Tight));
        Assert.That(h.Step(MemoryLevel.Tight, Node(50), S, T0.AddMinutes(20)).Level, Is.EqualTo(MemoryLevel.Tight), "the clear minute starts now");
        Assert.That(h.Step(MemoryLevel.Tight, Node(50), S, T0.AddMinutes(21)).Level, Is.EqualTo(MemoryLevel.Ok));
    }

    [Test]
    public void Admit_carries_the_guards_level_and_fits()
    {
        var reading = Node(99);
        var g = new MemoryGuard { Read = () => reading };
        Assert.That(g.Admit(S, T0) is { Level: MemoryLevel.Emergency, Fits: 0 }, Is.True);
        reading = Node(50);
        Assert.That(g.Admit(S, T0.AddSeconds(10))!.Level, Is.EqualTo(MemoryLevel.Emergency), "down only a step at a time");
        Assert.That(new MemoryGuard { Read = () => Node() }.Admit(S, T0) is { Level: MemoryLevel.Ok, Admits: true }, Is.True);
        Assert.That(g.Admit(S with { MemoryGuard = false }, T0), Is.Null);
    }
}
