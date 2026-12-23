using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5553: the Foreman's pass over judged CLIs, and the row it writes.</summary>
public class ForemanLoopTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
    private static readonly OrchestratorSettings Settings = new();
    private string dir = "";
    private readonly List<string> said = [];

    [SetUp]
    public void SetUp()
    {
        dir = Directory.CreateTempSubdirectory("foreman-loop").FullName;
        said.Clear();
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }

    private JsonStore Store => new(dir);

    private ForemanLoop Loop(Func<ForemanVerdict, ForemanLoop.Offer> offer) => new(new ContextCycler(dir), Store, said.Add) { OfferFor = offer };

    private static SchedulePlan Plan() => new([], [], 1, 0, null, []);

    private static ForemanVerdict Idle(string id, int pid, double seconds) => new(id, "Repo", pid, null, ForemanState.Idle, IdleSinceUtc: Now.AddSeconds(-seconds));

    private static ForemanLoop.Offer Gets(params string[] tickets) => new(["Repo"], tickets, false, null, null);

    private static ForemanStatus Pass(ForemanLoop loop, SchedulePlan plan, DateTime at, params ForemanVerdict[] verdicts) =>
        loop.Pass(ForemanModes.Watch, verdicts, [.. verdicts.Select(v => new TermSessionRecord { Id = v.HostSession })], null!, plan, Settings, at);

    [Test]
    public void A_CLI_idle_past_the_act_after_time_is_named_its_ticket_and_one_not_yet_there_is_not()
    {
        using var loop = Loop(_ => Gets("A-T1"));
        var status = Pass(loop, Plan(), Now, Idle("a", 1, 45), Idle("b", 2, 30));
        Assert.That(status.Clis.Select(c => (c.Session, c.NextTicket)), Is.EqualTo(new (string, string?)[] { ("a", "A-T1"), ("b", null) }));
    }

    [Test]
    public void Two_CLIs_are_never_named_the_same_ticket_and_the_longest_idle_gets_it()
    {
        using var loop = Loop(_ => Gets("A-T1"));
        var status = Pass(loop, Plan(), Now, Idle("a", 1, 50), Idle("b", 2, 90));
        Assert.That(status.Clis.Select(c => (c.Session, c.NextTicket)), Is.EqualTo(new (string, string?)[] { ("b", "A-T1"), ("a", null) }));
        Assert.That(status.Clis[1].Reason, Is.EqualTo(nameof(NextHold.BeingWorked)));
    }

    [Test]
    public void What_a_CLI_would_get_is_worked_out_once_for_each_plan()
    {
        var asked = 0;
        using var loop = Loop(_ => { asked++; return Gets("A-T1"); });
        var plan = Plan();
        Pass(loop, plan, Now, Idle("a", 1, 50));
        Pass(loop, plan, Now.AddSeconds(5), Idle("a", 1, 50));
        Assert.That(asked, Is.EqualTo(1));
        Pass(loop, Plan(), Now.AddSeconds(10), Idle("a", 1, 50));
        Assert.That(asked, Is.EqualTo(2));
    }

    [Test]
    public void An_unchanged_decision_is_logged_once()
    {
        using var loop = Loop(_ => Gets("A-T1"));
        for (var i = 0; i < 3; i++) Pass(loop, Plan(), Now.AddSeconds(5 * i), Idle("a", 1, 50));
        Assert.That(said, Has.Count.EqualTo(1));
        Assert.That(said[0], Does.Contain("would get A-T1"));
    }

    [Test]
    public void Idle_time_past_the_limit_is_counted_by_reason_and_read_back()
    {
        using var loop = Loop(_ => new(["Repo"], [], false, NextHold.NoApprovedWork, "nothing approved"));
        Pass(loop, Plan(), Now, Idle("a", 1, 58));
        Pass(loop, Plan(), Now.AddSeconds(5), Idle("a", 1, 58)); // 63 s idle: 3 past the limit
        var status = Pass(loop, Plan(), Now.AddSeconds(10), Idle("a", 1, 58));
        Assert.That(status.IdleSecondsByReason[nameof(NextHold.NoApprovedWork)], Is.EqualTo(8).Within(0.01));
        Assert.That(status.IdleSeconds, Is.EqualTo(8).Within(0.01));
    }

    [Test]
    public void The_row_is_written_and_switched_off_says_so()
    {
        using var loop = Loop(_ => Gets("A-T1"));
        Pass(loop, Plan(), Now, Idle("a", 1, 50));
        Assert.That(Store.TryLoad<ForemanStatus>(ForemanLoop.StateName, out var row), Is.True);
        Assert.That((row.Mode, row.Clis.Single().NextTicket), Is.EqualTo((ForemanModes.Watch, "A-T1")));
        ForemanLoop.SaveOff(Store, Now);
        Store.TryLoad(ForemanLoop.StateName, out row);
        Assert.That((row!.Mode, row!.Clis.Count), Is.EqualTo((ForemanModes.Off, 0)));
    }
}
