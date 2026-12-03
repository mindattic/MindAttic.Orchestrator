using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2571: the cluster pace is a pure function of the <c>mesh_burn</c> rows, so every peer computes the same sum
/// and the same split; and the offline fallback stops short of each cutoff.</summary>
public sealed class MeshPaceTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Pace Paced(int allowance, double recentPerHour = 600, double sustainable = 6000, double? perSession = 1200) =>
        new(PaceMode.Unpaced, 4, sustainable, recentPerHour, perSession, null, null, "") { SubagentAllowance = allowance };

    private static MeshBurn.Row Row(string machine, double tpm, int subagents, int demand, double? five = null, DateTime? at = null,
        double? week = null) =>
        new(machine, "a@x.com", five, five is null ? null : Now.AddHours(2), week, week is null ? null : Now.AddDays(3), at, tpm, subagents, demand, Now);

    [Test]
    public void Split_IsProportionalToDemand_WithLeftoversToLargestRemainders()
    {
        var shares = MeshPace.Split(10, [("rig", 3), ("laptop", 1), ("box", 2)]);
        // exact: rig 5.0, laptop 1.67, box 3.33 -> floors 5, 1, 3; one left to laptop's .67
        Assert.That(shares["rig"], Is.EqualTo(5));
        Assert.That(shares["laptop"], Is.EqualTo(2));
        Assert.That(shares["box"], Is.EqualTo(3));
    }

    [Test]
    public void Split_TiesGoByMachineId_WhateverOrderTheRowsCameIn()
    {
        var a = MeshPace.Split(3, [("zeta", 1), ("alpha", 1)]);
        var b = MeshPace.Split(3, [("alpha", 1), ("zeta", 1)]);
        Assert.That(a, Is.EquivalentTo(b));
        Assert.That(a["alpha"], Is.EqualTo(2));
        Assert.That(a["zeta"], Is.EqualTo(1));
    }

    [Test]
    public void Split_NoDemandAnywhere_WeighsMachinesAlike_AndNeverHandsOutMoreThanTheAllowance()
    {
        var shares = MeshPace.Split(5, [("b", 0), ("a", 0), ("c", 0)]);
        Assert.That(shares.Values.Sum(), Is.EqualTo(5));
        Assert.That(shares["a"], Is.EqualTo(2));
        Assert.That(shares["b"], Is.EqualTo(2));
        Assert.That(shares["c"], Is.EqualTo(1));
        Assert.That(MeshPace.Split(0, [("a", 4)])["a"], Is.EqualTo(0));
    }

    [Test]
    public void Online_EveryPeerComputesTheSameSplit_AndKeepsItsOwnShare()
    {
        var rig = Row("rig", 30, 3, 3);
        var laptop = Row("laptop", 10, 1, 1);
        var onRig = MeshPace.Online(Paced(8, recentPerHour: rig.TokensPerMinute * 60), new MeshPace.View(true, "rig", [laptop], 2), 3, 3);
        var onLaptop = MeshPace.Online(Paced(8, recentPerHour: laptop.TokensPerMinute * 60), new MeshPace.View(true, "laptop", [rig], 2), 1, 1);
        Assert.That(onRig.Pace.SubagentAllowance, Is.EqualTo(6));
        Assert.That(onLaptop.Pace.SubagentAllowance, Is.EqualTo(2));
        Assert.That(onRig.Usage.TokensPerMinute, Is.EqualTo(40).Within(1e-9));
        Assert.That(onLaptop.Usage.TokensPerMinute, Is.EqualTo(40).Within(1e-9));
        Assert.That(onRig.Usage.Subagents, Is.EqualTo(4));
        Assert.That(onRig.Usage.Machines.Select(m => (m.Machine, m.Allowance)), Is.EqualTo(onLaptop.Usage.Machines.Select(m => (m.Machine, m.Allowance))));
        Assert.That(onRig.Pace.Subagents, Is.EqualTo(3));
    }

    [Test]
    public void Online_SpareSessionsCountTheWholeClustersBurn()
    {
        // sustainable 6000/h, this machine 600/h, the other 3000/h (50/min): (6000 - 3600) / 1200 = 2
        var (pace, _) = MeshPace.Online(Paced(4), new MeshPace.View(true, "rig", [Row("laptop", 50, 0, 1)], 2), 0, 1);
        Assert.That(pace.SpareSessions, Is.EqualTo(2));
    }

    [Test]
    public void NewestReading_IsTheLatestFromAnyMachine()
    {
        var reading = MeshPace.NewestReading([Row("rig", 0, 0, 0, five: 40, at: Now.AddMinutes(-5)), Row("laptop", 0, 0, 0, five: 55, at: Now.AddMinutes(-1))]);
        Assert.That(reading?.FiveHour?.Percent, Is.EqualTo(55));
        Assert.That(reading?.AtUtc, Is.EqualTo(Now.AddMinutes(-1)));
        Assert.That(MeshPace.NewestReading([Row("rig", 5, 1, 1)]), Is.Null);
    }

    [Test]
    public void Fresh_DropsRowsOlderThanTheStaleWindowOnTheDatabasesClock()
    {
        var snapshot = new MeshBurn.Snapshot([Row("rig", 1, 0, 0) with { PublishedUtc = Now.AddSeconds(-30) }, Row("dead", 1, 0, 0) with { PublishedUtc = Now.AddMinutes(-10) }], Now);
        Assert.That(MeshPace.Fresh(snapshot, 120).Select(r => r.Machine), Is.EqualTo(new[] { "rig" }));
    }

    [Test]
    public void UsageReport_ShowsTheClusterTotalAndEachMachinesShare()
    {
        var (_, usage) = MeshPace.Online(Paced(8, recentPerHour: 1800), new MeshPace.View(true, "rig", [Row("laptop", 10, 1, 1)], 2), 3, 3);
        var line = UsageReport.ClusterText("Ryan", usage);
        Assert.That(line, Does.Contain("Ryan across the mesh"));
        Assert.That(line, Does.Contain("4 subagents of 8 allowed"));
        Assert.That(line, Does.Contain("laptop"));
        Assert.That(line, Does.Contain("share 6"));
        Assert.That(UsageReport.ClusterText("Ryan", new MeshPace.ClusterUsage(false, 0, 2, 1, [])), Does.Contain("can't be read"));
    }

    [Test]
    public void Offline_DividesTheAllowanceByTheMachinesLastSeen()
    {
        var pace = MeshPace.Offline(Paced(7), 2, 50, 98, 40, 90, 3);
        Assert.That(pace.SubagentAllowance, Is.EqualTo(3));
        Assert.That(pace.Stop, Is.False);
    }

    [Test]
    public void Offline_StopsAtTheFiveHourCutoffMinusTheMargin()
    {
        Assert.That(MeshPace.Offline(Paced(4), 1, 94.9, 98, 40, 90, 3).Stop, Is.False);
        var stopped = MeshPace.Offline(Paced(4), 1, 95, 98, 40, 90, 3);
        Assert.That(stopped.Stop, Is.True);
        Assert.That(stopped.SubagentAllowance, Is.EqualTo(0));
    }

    [Test]
    public void Offline_UltraLoginWithNoFiveHourWindow_StopsOnItsWeekAlone()
    {
        Assert.That(MeshPace.Offline(Paced(4), 2, null, 98, 86.9, 90, 3).Stop, Is.False);
        var stopped = MeshPace.Offline(Paced(4), 2, null, 98, 87, 90, 3);
        Assert.That(stopped.Stop, Is.True);
        Assert.That(stopped.Note, Does.Contain("week"));
    }

    [Test]
    public void Margin_IsThePeaksSummedOverTheHorizon_AsPointsOfTheWindow()
    {
        // (40k + 60k)/min x 360 s / 60 = 600k unseen; over a 10M window = 6 points
        Assert.That(MeshPace.Margin([40_000, 60_000], 10_000_000, 360, 3, 15), Is.EqualTo(6).Within(1e-9));
    }

    [Test]
    public void Margin_IsClampedToTheFloorAndCap()
    {
        Assert.That(MeshPace.Margin([1_000], 10_000_000, 360, 3, 15), Is.EqualTo(3));
        Assert.That(MeshPace.Margin([1_000_000], 10_000_000, 360, 3, 15), Is.EqualTo(15));
        Assert.That(MeshPace.Margin([], 10_000_000, 360, 3, 15), Is.EqualTo(3));
        Assert.That(MeshPace.Margin([1_000_000], 10_000_000, 360, 5, 2), Is.EqualTo(5), "a cap under the floor gives way to the floor");
    }

    [Test]
    public void Margin_WithBurnButNoKnownLimit_IsTheCap()
    {
        Assert.That(MeshPace.Margin([500], null, 360, 3, 15), Is.EqualTo(15));
        Assert.That(MeshPace.Margin([0], null, 360, 3, 15), Is.EqualTo(3));
    }

    [Test]
    public void Raise_KeepsTheHighestBurnInAWindow_AndStartsOverWhenItResets()
    {
        var five = Now.AddHours(2);
        var week = Now.AddDays(3);
        var peak = MeshPace.Raise(null, "rig", 100, five, week);
        peak = MeshPace.Raise(peak, "rig", 40, five.AddSeconds(5), week);
        Assert.That((peak.FiveHourPerMinute, peak.WeekPerMinute), Is.EqualTo((100d, 100d)));
        peak = MeshPace.Raise(peak, "rig", 40, five.AddHours(5), week);
        Assert.That((peak.FiveHourPerMinute, peak.WeekPerMinute), Is.EqualTo((40d, 100d)));
        peak = MeshPace.Raise(peak, "rig", 70, null, null);
        Assert.That((peak.FiveHourPerMinute, peak.WeekPerMinute), Is.EqualTo((70d, 100d)), "an unknown reset keeps the window");
    }

    [Test]
    public void Offline_StopsEachWindowAtItsOwnMargin()
    {
        Assert.That(MeshPace.Offline(Paced(4), 1, 92, 98, 77, 90, 5, 12).Stop, Is.False);
        Assert.That(MeshPace.Offline(Paced(4), 1, 93, 98, 77.9, 90, 5, 12).Stop, Is.True);
        var week = MeshPace.Offline(Paced(4), 1, 50, 98, 78, 90, 5, 12);
        Assert.That(week.Stop, Is.True);
        Assert.That(week.Note, Does.Contain("12 points early"));
    }

    [Test]
    public void UsageReport_ShowsTheDerivedOfflineMargin()
    {
        var (_, usage) = MeshPace.Online(Paced(8), new MeshPace.View(true, "rig", [Row("laptop", 10, 1, 1)], 2), 3, 3);
        var line = UsageReport.ClusterText("Ryan", usage with { FiveHourMarginPercent = 4.5, WeekMarginPercent = 3 });
        Assert.That(line, Does.Contain("4.5 points short of the 5-hour cutoff, 3 of the weekly"));
        var offline = UsageReport.ClusterText("Ryan", new MeshPace.ClusterUsage(false, 0, 2, 1, []) { FiveHourMarginPercent = 6, WeekMarginPercent = 3 });
        Assert.That(offline, Does.Contain("stopping 6 points short"));
    }

    [Test]
    public void Online_UltraWeeklyOnlyPace_IsSplitLikeAnyOther()
    {
        var weekly = Paced(5) with { Governing = "week" };
        var (pace, usage) = MeshPace.Online(weekly, new MeshPace.View(true, "rig", [Row("laptop", 0, 0, 1, week: 60, at: Now)], 2), 0, 1);
        // equal demand, one left over: it goes to the first machine id, "laptop"
        Assert.That(pace.SubagentAllowance, Is.EqualTo(2));
        Assert.That(usage.Machines.Single(m => m.Machine == "laptop").Allowance, Is.EqualTo(3));
        Assert.That(MeshPace.NewestReading([Row("laptop", 0, 0, 1, week: 60, at: Now)])?.Week?.Percent, Is.EqualTo(60));
    }
}
