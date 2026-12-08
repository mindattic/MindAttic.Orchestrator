using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using AgentsSlice = MindAttic.Orchestrator.Ui.Contract.AgentsSlice;
using AssignedSlice = MindAttic.Orchestrator.Ui.Contract.AssignedSlice;
using ReposSlice = MindAttic.Orchestrator.Ui.Contract.ReposSlice;
using WorkRead = MindAttic.Orchestrator.Ui.Dashboard.Work.WorkRead;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the work slices itself (M.ORCH-T4024): UiHost, with no WPF, publishes the assigned, agents and repos slices from
/// the login cards' read and a fixture of the rest.
/// </summary>
public sealed class UiHostWorkTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task UiHost_publishes_the_work_slices_from_Core_inputs()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var cards = UiHostLoginCardsTests.Fixture(now);
        var work = new WorkRead(Scheduler.Plan(cards.Snapshot, cards.Settings, []), new Dictionary<string, string>(),
            [
                new Agent { Id = "agt-1", Role = "reviewer", Owner = "bob@example.com", State = AgentBook.Idle, CreatedUtc = now.AddHours(-1) },
                new Agent { Id = "agt-2", Role = "implementer", Owner = "bob@example.com", State = AgentBook.Running, Unit = "M.ORCH-T1", CreatedUtc = now.AddHours(-2) },
            ],
            [], new Dictionary<string, string>());
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => cards, ReadWork = (_, _) => work }));
        var state = host.Service<IElectronState>();

        var assigned = await UiHostLoginCardsTests.Published<AssignedSlice>(state, OrchestratorStatePaths.Assigned, s => s.Logins.Count == 2);
        var agents = await UiHostLoginCardsTests.Published<AgentsSlice>(state, OrchestratorStatePaths.Agents, s => s.Logins.Count == 2);
        await UiHostLoginCardsTests.Published<ReposSlice>(state, OrchestratorStatePaths.Repos, s => s.Queue.Count == 0);

        Assert.Multiple(() =>
        {
            Assert.That(assigned.People.Select(p => p.Name), Is.EqualTo(new[] { "Unassigned", "Ann", "Bob" }));
            Assert.That(assigned.People.Single(p => p.Email == "ann@example.com").Trailing, Is.EqualTo("week 60% left"));
            Assert.That(assigned.Logins.Select(l => l.Login), Is.EqualTo(new[] { "ann@example.com", "bob@example.com" }));
            Assert.That(agents.Logins.Single(l => l.Login == "ann@example.com").Agents, Is.Empty);
            Assert.That(agents.Logins.Single(l => l.Login == "bob@example.com").Agents.Select(a => a.Id), Is.EqualTo(new[] { "agt-2", "agt-1" }));
        });
    }
}
