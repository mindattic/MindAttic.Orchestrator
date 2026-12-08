using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Guard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The guard slice (M.ORCH-T3877): the slice at each level from simulated readings, each command's effect, and a line
/// outside its setting's range refused.</summary>
[TestFixture]
public sealed class GuardModelTests
{
    private string dir = "";
    private JsonStore store = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Directory.CreateTempSubdirectory("guard").FullName;
        store = new JsonStore(dir);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, true);

    private GuardModel Model(MemoryState? memory) => new(store, (_, _) => memory);

    private static MemoryState At(MemoryLevel level, double freeGb) =>
        new(level, new MemoryReading(freeGb, 50, true, Simulated: true, UsedPercent: 99), $"{freeGb} GB free");

    [TestCase(MemoryLevel.Ok, 0)]
    [TestCase(MemoryLevel.Tight, 1)]
    [TestCase(MemoryLevel.Critical, 2)]
    [TestCase(MemoryLevel.Emergency, 3)]
    public void The_slice_at_each_level_holds_what_that_level_holds(MemoryLevel level, int held)
    {
        var slice = Model(At(level, level == MemoryLevel.Ok ? 20 : 0.5)).Tick();
        Assert.Multiple(() =>
        {
            Assert.That(slice.Level, Is.EqualTo(level));
            Assert.That(slice.Held, Has.Count.EqualTo(held));
            Assert.That(slice.Dormant, Is.False);
            Assert.That(slice.Reading!.Simulated, Is.True);
            Assert.That(slice.Fits, level == MemoryLevel.Ok ? Is.GreaterThan(0) : Is.EqualTo(0));
        });
    }

    [Test]
    public void Under_its_start_line_the_guard_is_dormant()
    {
        var calm = new MemoryState(MemoryLevel.Ok, new MemoryReading(30, 20, true, UsedPercent: 40), "");
        Assert.That(Model(calm).Tick().Dormant, Is.True);
    }

    [Test]
    public void Hold_and_release_switch_new_work_and_are_kept_as_actions()
    {
        var guard = Model(At(MemoryLevel.Ok, 20));
        Assert.That(GuardCommands.Hold(guard, true), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(store.LoadSettings().Allocate, Is.False);
            Assert.That(guard.Current.HeldByHand, Is.True);
            Assert.That(guard.Current.Actions[0].Kind, Is.EqualTo("hold"));
        });
        Assert.That(GuardCommands.Hold(guard, false), Is.True);
        Assert.That((store.LoadSettings().Allocate, guard.Current.Actions[0].Kind), Is.EqualTo((true, "release")));
    }

    [Test]
    public void Thresholds_are_written_inside_their_ranges_and_refused_outside()
    {
        var guard = Model(At(MemoryLevel.Ok, 20));
        Assert.That(GuardCommands.SetThresholds(guard, new GuardThresholdsCommand(TightGb: 6, StartPercent: 95)), Is.True);
        Assert.That((store.LoadSettings().MemoryTightGb, store.LoadSettings().MemoryGuardStartPercent), Is.EqualTo((6.0, 95.0)));

        var refused = new GuardThresholdsCommand(StartPercent: 150);
        Assert.Multiple(() =>
        {
            Assert.That(GuardCommands.Check(refused), Is.Not.Empty);
            Assert.That(GuardCommands.SetThresholds(guard, refused), Is.False);
            Assert.That(store.LoadSettings().MemoryGuardStartPercent, Is.EqualTo(95));
            Assert.That(GuardCommands.Check(new GuardThresholdsCommand()), Is.Not.Empty);
        });
    }

    [Test]
    public async Task Reclaim_runs_the_pass_and_records_what_it_said()
    {
        var dashboard = new DashboardCommands();
        var guard = Model(At(MemoryLevel.Tight, 3));
        var ran = 0;
        GuardCommands.Add(dashboard, guard, _ => { ran++; return "Trimmed 1.2 GB"; });

        var outcome = await dashboard.InvokeAsync(GuardReclaimCommand.Name);
        var refused = await dashboard.InvokeAsync(GuardThresholdsCommand.Name, new GuardThresholdsCommand(EmergencyGb: -1));

        Assert.Multiple(() =>
        {
            Assert.That((outcome.Ok, ran), Is.EqualTo((true, 1)));
            Assert.That(guard.Current.Actions[0], Is.EqualTo(new GuardAction(guard.Current.Actions[0].AtUtc, "reclaim", "Trimmed 1.2 GB")));
            Assert.That(refused.Ok, Is.False);
        });
    }
    [Test]
    public void The_daemons_sheds_show_with_their_ticket_ids_newest_first_within_KeepActions()
    {
        var start = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < GuardModel.KeepActions + 3; i++)
            GuardSheds.Record(store, new GuardShed(start.AddMinutes(i), $"M.ORCH-T{i}", $"agent-{i}", "jo@example.com"));

        var actions = Model(At(MemoryLevel.Critical, 0.5)).Tick().Actions;

        Assert.Multiple(() =>
        {
            Assert.That(actions, Has.Count.EqualTo(GuardModel.KeepActions));
            Assert.That(actions[0].Kind, Is.EqualTo("shed"));
            Assert.That(actions[0].TicketId, Is.EqualTo($"M.ORCH-T{GuardModel.KeepActions + 2}"));
            Assert.That(actions[0].Text, Does.Contain($"agent-{GuardModel.KeepActions + 2}"));
            Assert.That(actions.Select(a => a.AtUtc), Is.Ordered.Descending);
        });
    }
}
