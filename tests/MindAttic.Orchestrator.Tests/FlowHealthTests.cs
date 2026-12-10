using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Health;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using NUnit.Framework;
using MemoryLevel = MindAttic.Orchestrator.Activity.MemoryLevel;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Flow's health rules (M.ORCH-T4700): each rule graded from a small fixture.</summary>
public sealed class FlowHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly FlowHealthLimits Limits = FlowHealthLimits.Of(new OrchestratorSettings());

    private static FlowEdge Edge(string kind, string id, string? path = null) => new(id, kind, "p:a:x", "p:a:y", null, path);

    private static FlowEdgeMetrics Row(long? queue = null, DateTimeOffset? last = null, double? roundTripMs = null) =>
        new(0, 0, 0, 0, queue, last?.ToString("O"), 0, roundTripMs);

    private static FlowHealthInputs Inputs(
        IEnumerable<FlowEdge>? edges = null,
        IDictionary<string, FlowEdgeMetrics>? rows = null,
        IEnumerable<FlowExpectedHost>? hosts = null,
        IDictionary<string, MemoryLevel>? memory = null,
        IEnumerable<FlowLoginUse>? logins = null,
        long? turnsRunning = null) =>
        new(new FlowTopologySlice([new FlowNode("m:a", "machine", null, "a")], edges?.ToList() ?? []),
            new FlowMetricsSlice(Now.ToString("O"), new Dictionary<string, FlowEdgeMetrics>(rows ?? new Dictionary<string, FlowEdgeMetrics>())),
            hosts?.ToList() ?? [],
            new Dictionary<string, MemoryLevel>(memory ?? new Dictionary<string, MemoryLevel>()),
            logins?.ToList() ?? [],
            turnsRunning,
            Now);

    private static FlowGrade EdgeGrade(FlowHealthInputs inputs, string id) => FlowHealth.Grade(inputs, Limits).Edges[id];

    [Test]
    public void Wire_words_match_the_renderer()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FlowHealth.ToWire(HealthGrade.Healthy), Is.EqualTo("healthy"));
            Assert.That(FlowHealth.ToWire(HealthGrade.Degraded), Is.EqualTo("degraded"));
            Assert.That(FlowHealth.ToWire(HealthGrade.Unhealthy), Is.EqualTo("unhealthy"));
        });
    }

    [Test]
    public void An_idle_edge_is_healthy()
    {
        var grade = EdgeGrade(Inputs([Edge("bus", "e")], new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row() }), "e");
        Assert.That(grade, Is.EqualTo(FlowGrade.Healthy));
    }

    [TestCase(5, HealthGrade.Healthy)]
    [TestCase(10, HealthGrade.Degraded)]
    [TestCase(30, HealthGrade.Unhealthy)]
    public void A_queued_edge_stalls_by_its_idle_seconds(int idleSeconds, HealthGrade expected)
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row(queue: 512, last: Now.AddSeconds(-idleSeconds)) };
        Assert.That(EdgeGrade(Inputs([Edge("term-pipe", "e")], rows), "e").Grade, Is.EqualTo(expected));
    }

    [Test]
    public void A_queued_edge_never_sent_is_unhealthy()
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row(queue: 1) };
        var grade = EdgeGrade(Inputs([Edge("bus", "e")], rows), "e");
        Assert.That(grade.Grade, Is.EqualTo(HealthGrade.Unhealthy), grade.Reason);
    }

    [Test]
    public void A_mesh_link_with_no_round_trip_is_down()
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row(last: Now) };
        var grade = EdgeGrade(Inputs([Edge("mesh", "e", "direct")], rows), "e");
        Assert.Multiple(() =>
        {
            Assert.That(grade.Grade, Is.EqualTo(HealthGrade.Unhealthy));
            Assert.That(grade.Reason, Does.Contain("down"));
        });
    }

    [Test]
    public void A_tailscale_mesh_link_is_not_graded_on_round_trip()
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row(last: Now) };
        Assert.That(EdgeGrade(Inputs([Edge("mesh", "e", "tailscale")], rows), "e").Grade, Is.EqualTo(HealthGrade.Healthy));
    }

    [TestCase("relay", HealthGrade.Degraded)]
    [TestCase("relay-ws", HealthGrade.Degraded)]
    [TestCase("lan", HealthGrade.Healthy)]
    public void A_relayed_mesh_link_is_degraded(string path, HealthGrade expected)
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row(last: Now, roundTripMs: 20) };
        Assert.That(EdgeGrade(Inputs([Edge("mesh", "e", path)], rows), "e").Grade, Is.EqualTo(expected));
    }

    [Test]
    public void A_missing_expected_host_is_unhealthy()
    {
        var report = FlowHealth.Grade(Inputs(hosts: [new FlowExpectedHost("p:a:chathost", null)]), Limits);
        Assert.That(report.Nodes["p:a:chathost"].Grade, Is.EqualTo(HealthGrade.Unhealthy));
    }

    [TestCase(10, HealthGrade.Degraded)]
    [TestCase(600, HealthGrade.Healthy)]
    public void A_host_just_started_is_restarting(int upSeconds, HealthGrade expected)
    {
        var report = FlowHealth.Grade(Inputs(hosts: [new FlowExpectedHost("p:a:uihost", Now.AddSeconds(-upSeconds))]), Limits);
        Assert.That(report.Nodes["p:a:uihost"].Grade, Is.EqualTo(expected));
    }

    [TestCase(MemoryLevel.Ok, HealthGrade.Healthy)]
    [TestCase(MemoryLevel.Tight, HealthGrade.Degraded)]
    [TestCase(MemoryLevel.Critical, HealthGrade.Unhealthy)]
    [TestCase(MemoryLevel.Emergency, HealthGrade.Unhealthy)]
    public void The_memory_guard_grades_its_machine(MemoryLevel level, HealthGrade expected)
    {
        var report = FlowHealth.Grade(Inputs(memory: new Dictionary<string, MemoryLevel> { ["m:a"] = level }), Limits);
        Assert.That(report.Nodes["m:a"].Grade, Is.EqualTo(expected));
    }

    [TestCase(80, 50, HealthGrade.Healthy)]
    [TestCase(94, 50, HealthGrade.Degraded)]
    [TestCase(98, 50, HealthGrade.Unhealthy)]
    [TestCase(50, 86, HealthGrade.Degraded)]
    [TestCase(50, 90, HealthGrade.Unhealthy)]
    public void A_login_is_graded_against_its_cutoffs(double fiveHour, double weekly, HealthGrade expected)
    {
        var report = FlowHealth.Grade(Inputs(logins: [new FlowLoginUse("a@x", fiveHour, 98, weekly, 90)]), Limits);
        Assert.That(report.Logins["a@x"].Grade, Is.EqualTo(expected));
    }

    [TestCase(1, 2, HealthGrade.Healthy)]
    [TestCase(1, 5, HealthGrade.Degraded)]
    [TestCase(1, 15, HealthGrade.Unhealthy)]
    [TestCase(0, 60, HealthGrade.Healthy)]
    public void A_running_turn_with_no_chat_event_is_silent(long turns, int silentMinutes, HealthGrade expected)
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["c"] = Row(last: Now.AddMinutes(-silentMinutes)) };
        var grade = EdgeGrade(Inputs([Edge(ChatHostFlow.ClaudeKind, "c")], rows, turnsRunning: turns), "c");
        Assert.That(grade.Grade, Is.EqualTo(expected));
    }

    [Test]
    public void A_node_takes_its_worst_check()
    {
        var report = FlowHealth.Grade(Inputs(
            hosts: [new FlowExpectedHost("m:a", Now.AddSeconds(-1))],
            memory: new Dictionary<string, MemoryLevel> { ["m:a"] = MemoryLevel.Critical }), Limits);
        Assert.Multiple(() =>
        {
            Assert.That(report.Nodes["m:a"].Grade, Is.EqualTo(HealthGrade.Unhealthy));
            Assert.That(report.Nodes["m:a"].Reason, Does.StartWith("memory critical").And.Contain("restarted"));
        });
    }

    [Test]
    public void A_stale_peer_machine_is_degraded_stale_not_healthy()
    {
        var report = FlowHealth.Grade(Inputs() with { Stale = ["m:b"] }, Limits);
        Assert.Multiple(() =>
        {
            Assert.That(report.Nodes["m:b"], Is.EqualTo(new FlowGrade(HealthGrade.Degraded, "stale")));
            Assert.That(report.Nodes["m:a"], Is.EqualTo(FlowGrade.Healthy));
        });
    }

    [Test]
    public void The_text_report_lists_what_is_not_healthy_worst_first()
    {
        var rows = new Dictionary<string, FlowEdgeMetrics> { ["e"] = Row(last: Now, roundTripMs: 20) };
        var report = FlowHealth.Grade(Inputs(
            [Edge("mesh", "e", "relay")], rows,
            memory: new Dictionary<string, MemoryLevel> { ["m:a"] = MemoryLevel.Emergency }), Limits);

        var lines = FlowHealth.Render(report).TrimEnd('\n').Split('\n');
        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Does.StartWith("Flow: unhealthy"));
            Assert.That(lines, Has.Length.EqualTo(3));
            Assert.That(lines[1], Does.Contain("unhealthy").And.Contain("m:a"));
            Assert.That(lines[2], Does.Contain("degraded").And.Contain(" e: relayed"));
        });
    }
}
