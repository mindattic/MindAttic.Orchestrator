using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Work;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The queue row's Start and Release run in Core (M.ORCH-T4047): over a fixture queue with no WPF, Start dispatches a
/// workable ticket and Release drops a claim; an unknown ticket, an unapproved one, a claimed one and the API key are refused.</summary>
[TestFixture]
public sealed class QueueCommandsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static Ticket T(string id, string type) => new(id, "2026-10-01", type, "open", $"summary of {id}", "");

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var snapshot = new Snapshot(now, [new RepoStatus("A", Path.Combine(dir, "A"), RepoState.Dormant, [], [],
            [T("A-T1", "fix"), T("A-T2", "feature"), T("A-T3", "fix")], null, default)], []) { GlobalEmail = "ann@example.com" };
        var read = UiHostLoginCardsTests.Fixture(now) with { Snapshot = snapshot };
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadLoginCards = _ => read,
        };
        model.Store.SaveAssignments([new Assignment("A-T3", "A", Path.Combine(dir, "A"), "Claude", now, false)]);
        model.LoginsFeed.Tick();
        return model;
    }

    [Test]
    public void Both_commands_are_run_by_core()
    {
        var commands = NewModel().Commands;

        Assert.That(new[] { StartQueueCommand.Name, ReleaseQueueCommand.Name }.Select(n => commands.Find(n)?.Handled), Has.All.EqualTo(true));
    }

    [Test]
    public void Start_dispatches_a_workable_ticket_on_the_login_a_new_tab_gets()
    {
        var model = NewModel();
        var started = new List<(string Id, string Provider, Dispatcher.TabLogin? Login)>();

        var acted = QueueCommands.Start(model, "a-t1", null, (q, p, l) =>
        {
            started.Add((q.Id, p, l));
            return new Dispatcher.Result(true, "Started A-T1 in A.", null);
        });

        Assert.That(acted, Is.EqualTo(new QueueActed(true, "Started A-T1 in A.")));
        Assert.That(started, Is.EqualTo(new[] { ("A-T1", "Claude", (Dispatcher.TabLogin?)null) }));
    }

    [Test]
    public void Start_refuses_an_unknown_unapproved_or_claimed_ticket_and_the_api_key()
    {
        var model = NewModel();
        var dispatched = 0;
        Dispatcher.Result Dispatch(QueueItem q, string p, Dispatcher.TabLogin? l)
        {
            dispatched++;
            return new(true, "", null);
        }

        Assert.Multiple(() =>
        {
            Assert.That(QueueCommands.Start(model, "A-T9", null, Dispatch), Is.EqualTo(new QueueActed(false, "A-T9 isn't in the queue.")));
            Assert.That(QueueCommands.Start(model, "A-T2", null, Dispatch).Message, Does.Contain("waits for approval"));
            Assert.That(QueueCommands.Start(model, "A-T3", null, Dispatch).Message, Does.Contain("being worked already"));
            Assert.That(QueueCommands.Start(model, "A-T1", Billing.ApiKeyPerson.Email, Dispatch).Ok, Is.False);
            Assert.That(dispatched, Is.Zero);
        });
    }

    [Test]
    public void Release_drops_a_claim_and_refuses_a_ticket_nobody_claims()
    {
        var model = NewModel();

        Assert.Multiple(() =>
        {
            Assert.That(QueueCommands.Release(model, "A-T9"), Is.EqualTo(new QueueActed(false, "A-T9 isn't claimed.")));
            Assert.That(QueueCommands.Release(model, "A-T3"), Is.EqualTo(new QueueActed(true, "A-T3 is back in the queue.")));
            Assert.That(model.Store.LoadAssignments(), Is.Empty);
        });
    }
}
