using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;
using NUnit.Framework;
using MemoryLevel = MindAttic.Orchestrator.Activity.MemoryLevel;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The flow.health slice (M.ORCH-T4715): graded from fixture inputs, raised only when a grade or reason changes.</summary>
public sealed class FlowHealthModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly FlowHealthLimits Limits = FlowHealthLimits.Of(new OrchestratorSettings());

    private static FlowHealthInputs Inputs(MemoryLevel memory = MemoryLevel.Ok, double weeklyUsed = 10) =>
        new(new FlowTopologySlice([new FlowNode("m:a", "machine", null, "a")], []),
            new FlowMetricsSlice(Now.ToString("O"), new Dictionary<string, FlowEdgeMetrics>()),
            [new FlowExpectedHost("p:a:uihost", Now.AddHours(-1)), new FlowExpectedHost("p:a:chathost", null)],
            new Dictionary<string, MemoryLevel> { ["m:a"] = memory },
            [new FlowLoginUse("a@x.com", 10, 98, weeklyUsed, 90)],
            null,
            Now);

    [Test]
    public void Slice_carries_wire_grades_and_reasons()
    {
        var model = new FlowHealthModel(() => Inputs(MemoryLevel.Tight), () => Limits);

        Assert.That(model.Refresh(), Is.True);
        var slice = model.Current;

        Assert.That(((IUiSliceSource)model).StatePath, Is.EqualTo(OrchestratorStatePaths.FlowHealth));
        Assert.That(slice.Status, Is.EqualTo("unhealthy"));
        Assert.That(slice.Nodes["m:a"], Is.EqualTo(new FlowHealthEntry("degraded", "memory tight")));
        Assert.That(slice.Nodes["p:a:uihost"], Is.EqualTo(new FlowHealthEntry("healthy", "")));
        Assert.That(slice.Nodes["p:a:chathost"], Is.EqualTo(new FlowHealthEntry("unhealthy", "not running")));
        Assert.That(slice.Logins["a@x.com"].Grade, Is.EqualTo("healthy"));
    }

    [Test]
    public void Changed_is_raised_only_when_a_grade_or_reason_differs()
    {
        var inputs = Inputs();
        var model = new FlowHealthModel(() => inputs, () => Limits);
        var raised = 0;
        model.Changed += () => raised++;

        Assert.That(model.Refresh(), Is.True);
        Assert.That(model.Refresh(), Is.False);
        Assert.That(raised, Is.EqualTo(1));

        inputs = Inputs(weeklyUsed: 85);
        Assert.That(model.Refresh(), Is.True);
        Assert.That(model.Current.Logins["a@x.com"].Grade, Is.EqualTo("degraded"));
        Assert.That(raised, Is.EqualTo(2));
    }
}
