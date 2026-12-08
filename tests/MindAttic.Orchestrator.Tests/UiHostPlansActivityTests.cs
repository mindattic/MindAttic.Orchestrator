using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using LiveActivitySlice = MindAttic.Orchestrator.Ui.Contract.LiveActivitySlice;
using PlansSlice = MindAttic.Orchestrator.Ui.Contract.PlansSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the plans rows and the activity slice itself (M.ORCH-T4026): UiHost, with no WPF, publishes the saved plans and
/// the sessions running with no ticket from the login cards' read and a fixture of the plans.
/// </summary>
public sealed class UiHostPlansActivityTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task UiHost_publishes_the_plans_and_activity_from_Core_inputs()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var fixture = UiHostLoginCardsTests.Fixture(now);
        var cards = fixture with
        {
            Snapshot = fixture.Snapshot with
            {
                Agents =
                [
                    new AgentBoardRow("s-1", "MindAttic.Orchestrator", null, null, now.AddMinutes(-3), now, AgentState.Working, "", false, new TokenUsage(1, 2, 3, 4), []) { Doing = "Reading files" },
                    new AgentBoardRow("s-2", "MindAttic.Tickets", "M.TIX-T1", "fix", now, now, AgentState.Working, "", false, new TokenUsage(1, 2, 3, 4), []),
                ],
            },
        };
        IReadOnlyList<PlanEntry> plans = [new PlanEntry("Cut-over", "MindAttic.Orchestrator", "Make Electron the default", null, Path.Combine(dir, "cut-over.md"), now)];
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => cards, ReadPlans = (_, _) => plans }));
        var state = host.Service<IElectronState>();

        var published = await UiHostLoginCardsTests.Published<PlansSlice>(state, OrchestratorStatePaths.Plans, s => s.Rows.Count == 1);
        var activity = await UiHostLoginCardsTests.Published<LiveActivitySlice>(state, OrchestratorStatePaths.Activity, s => s.Rows.Count == 1);

        Assert.Multiple(() =>
        {
            Assert.That(published.Rows.Single().Title, Is.EqualTo("Cut-over"));
            Assert.That((activity.Rows.Single().SessionId, activity.Rows.Single().Summary), Is.EqualTo(("s-1", "Reading files")));
        });
    }
}
