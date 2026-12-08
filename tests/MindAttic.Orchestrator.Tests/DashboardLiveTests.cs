using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard.Live;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3688: live activity, host stats and the status stream's readings run in Core, without WPF.</summary>
[TestFixture]
public sealed class DashboardLiveTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private const long Gb = 1024L * 1024 * 1024;

    private static AgentBoardRow Agent(string session, string? ticket, AgentState state, DateTime started, string? doing = null) =>
        new(session, "Repo" + session, ticket, null, started, started, state, "Working", false, new TokenUsage(0, 0, 0, 0), []) { Doing = doing };

    [Test]
    public void Live_activity_lists_running_sessions_with_no_ticket()
    {
        var model = new LiveActivityModel();
        model.Sync([
            Agent("a", null, AgentState.Working, Now, "Reading Foo.cs"),
            Agent("b", null, AgentState.HeldByPace, Now),
            Agent("c", "X-T1", AgentState.Working, Now),
            Agent("d", null, AgentState.Waiting, Now),
        ], Now);

        Assert.That(model.Current.Rows.Select(r => r.SessionId), Is.EqualTo(new[] { "a", "b" }), "not one with a ticket, nor one waiting on you");
        Assert.That(model.Current.Rows.Select(r => r.Summary), Is.EqualTo(new[] { "Reading Foo.cs", "Working" }), "its tool call, else its state's detail");
    }

    [Test]
    public void A_ticketless_session_past_the_grace_period_is_flagged_once()
    {
        var model = new LiveActivityModel();
        var started = Now - LiveActivityModel.TicketlessFlagAfter;
        var agents = new[] { Agent("a", null, AgentState.Working, started), Agent("b", null, AgentState.Working, Now) };

        Assert.That(model.Sync(agents, Now).Select(r => r.SessionId), Is.EqualTo(new[] { "a" }));
        Assert.That(model.Sync(agents, Now.AddSeconds(5)), Is.Empty, "said once per session");
        model.Sync([], Now.AddSeconds(10));
        Assert.That(model.Sync(agents, Now.AddSeconds(15)).Select(r => r.SessionId), Is.EqualTo(new[] { "a" }), "flagged again once it went away and came back");
        Assert.That(LiveActivityModel.OverdueNotice("Repo"), Is.EqualTo("Repo's CLI has been running 15m+ with no ticket attributed."));
    }

    [Test]
    public void Host_stats_words_follow_the_memory_guard_and_disk_hold()
    {
        var model = new HostStatsModel();
        Assert.That(model.RamUtilizationText, Is.Empty, "nothing before the first read");

        var reading = new MemoryReading(4, 50, false);
        model.Apply([new DriveStat("C:\\", 16.45, 88)], (95, 31.34), new MemoryState(MemoryLevel.Ok, reading, ""), false, null, []);
        Assert.That(model.RamUtilizationText, Is.EqualTo("31.3 GB (5%) Free"));
        Assert.That(model.RamCalmText, Is.EqualTo(model.RamUtilizationText));
        Assert.That(model.HasResourceMessages, Is.False);

        model.Apply([], (95, 31.34), new MemoryState(MemoryLevel.Tight, reading, ""), false, null, []);
        Assert.That(model.RamCalmText, Is.Empty);
        Assert.That(model.RamWarnText, Is.EqualTo("31.3 GB (5%) Free · holding new work"));
        Assert.That(model.ResourceWarnMessage, Is.EqualTo("Holding new work"));

        var hold = new DiskHold(new DriveFree("D:\\", 1.23), 5, 10);
        model.Apply([], (95, 31.34), new MemoryState(MemoryLevel.Critical, reading, ""), true, hold, ["amy@example.com"]);
        Assert.That(model.RamBadText, Is.EqualTo("31.3 GB (5%) Free · RAM critical"));
        Assert.That(model.ResourceBadMessage, Is.EqualTo("RAM critical · Disk full · holding new work (D:\\ 1.2 GB free)"));
        Assert.That(model.ResourceSeparator, Is.Empty, "no warning part past tight");
        Assert.That(model.AllocatePausedText, Is.EqualTo(HostStatsModel.AllocatePausedLine(true)));
        Assert.That(model.ConnectedMembersText, Is.EqualTo("1 member connected"));
        Assert.That(HostStatsModel.ConnectedMembersLine(["a", "b"]), Is.EqualTo("2 members connected"));
    }

    [Test]
    public void Host_stats_keep_each_mesh_node_by_machine()
    {
        var model = new HostStatsModel();
        model.SetNodes([
            new MeshResources.Row("zed", Now, 3, 64 * Gb, 16 * Gb, 42.5, []),
            new MeshResources.Row("omni", Now, 1, 32 * Gb, 8 * Gb, null, []),
        ]);
        model.Apply([], (10, 50), null, false, null, []);

        Assert.That(model.Current.Nodes.Select(n => n.Machine), Is.EqualTo(new[] { "omni", "zed" }), "a local apply keeps the nodes");
        var zed = model.Node("ZED")!;
        Assert.That(zed.CpuPercent, Is.EqualTo(42.5));
        Assert.That(zed.RamUsedPercent, Is.EqualTo(75));
        Assert.That(zed.RamFreeGb, Is.EqualTo(16));
        Assert.That(model.Node("gone"), Is.Null);
        model.SetNodes(null);
        Assert.That(model.Current.Nodes, Is.Empty, "outside a mesh");
    }

    [Test]
    public void Live_readings_merge_by_login_and_say_a_sign_in_change()
    {
        var readings = new LiveReadings();
        Assert.That(readings.Apply([new MeterReading { Email = "a@x.com", FiveHourPercent = 10, ReadUtc = Now, SignedIn = true }]), Is.False);
        Assert.That(readings.Apply([new MeterReading { Email = "A@x.com", WeekPercent = 20, ReadUtc = Now.AddSeconds(1) }]), Is.False);
        var merged = readings.Get(MeterReading.KeyOf("a@x.com"))!;
        Assert.That((merged.ReadUtc, merged.SignedIn), Is.EqualTo((Now.AddSeconds(1), (bool?)true)), "one reading per login, merged");
        Assert.That(readings.Apply([new MeterReading { Email = "a@x.com", ReadUtc = Now.AddSeconds(2), SignedIn = false }]), Is.True);
        Assert.That(LiveReadings.Window(20, Now.AddHours(1), 30, Now.AddHours(1), Now), Is.EqualTo(30));
        Assert.That(LiveReadings.Window(20, Now.AddMinutes(-1), 30, null, Now), Is.Null);
    }
}
