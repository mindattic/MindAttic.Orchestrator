using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using BillingSlice = MindAttic.Orchestrator.Ui.Contract.BillingSlice;
using CoreLive = MindAttic.Orchestrator.Ui.Dashboard.Live;
using CoreTabs = MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using HostStatsSlice = MindAttic.Orchestrator.Ui.Contract.HostStatsSlice;
using TabsSlice = MindAttic.Orchestrator.Ui.Contract.TabsSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the tabs, hostStats and billing slices itself (M.ORCH-T4046): UiHost, with no WPF, publishes this machine's hosted
/// CLIs as tabs, its readings and the snapshot's billing from the login cards' read and fixtures of the rest.
/// </summary>
public sealed class UiHostTabsHostStatusTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public void Hosted_sessions_become_tabs_under_their_login_with_their_badge()
    {
        var now = DateTime.UtcNow;
        var cards = UiHostLoginCardsTests.Fixture(now);
        TermSessionRecord[] sessions =
        [
            new() { Id = "s-2", Login = "bob@example.com", Repo = "MindAttic.Tickets", StartedUtc = now.AddMinutes(-1) },
            new() { Id = "s-1", Repo = "MindAttic.Orchestrator", StartedUtc = now.AddMinutes(-5) },
            new() { Id = "s-3", Title = "Launcher", StartedUtc = now.AddMinutes(-4) },
            new() { Id = "s-4", Repo = "Gone", State = TermSessionStates.Exited, StartedUtc = now },
        ];
        var badges = new Dictionary<string, TermActivityEntry> { ["s-1"] = new(TermActivity.Busy, 0), ["s-3"] = new(TermActivity.Asking, 0) };

        var tabs = CoreTabs.TabsFeed.Build(sessions, badges, cards);

        var ann = tabs.Single(t => t.Login == "ann@example.com").Tabs;
        var bob = tabs.Single(t => t.Login == "bob@example.com").Tabs.Single();
        Assert.Multiple(() =>
        {
            Assert.That(ann.Select(t => (t.Id, t.Title, t.Status)), Is.EqualTo(new[]
            {
                ("s-1", "MindAttic.Orchestrator", CoreTabs.TabState.Busy),
                ("s-3", "Launcher", CoreTabs.TabState.Asking),
            }));
            Assert.That((bob.Id, bob.Status), Is.EqualTo(("s-2", CoreTabs.TabState.Locked)));
            Assert.That(tabs.SelectMany(t => t.Tabs).Any(t => t.Id == "s-4"), Is.False);
        });
    }

    [Test]
    public async Task UiHost_publishes_the_tabs_host_stats_and_billing_from_Core_inputs()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var fixture = UiHostLoginCardsTests.Fixture(now);
        var cards = fixture with
        {
            Snapshot = fixture.Snapshot with { Billing = new BillingStatus(BillingModes.Api, now, "Billing the API key", []) },
        };
        IReadOnlyList<CoreTabs.LoginTabs> tabs =
            [new("ann@example.com", [new CoreTabs.TabEntry("s-1", CoreTabs.TabKind.Terminal, "MindAttic.Orchestrator", CoreTabs.TabState.Busy, null, "")])];
        var host = new CoreLive.HostStatusRead([new CoreLive.DriveStat("C:\\", 120, 40)], (55, 14), null, true, null, ["amy@example.com"]);
        await using var app = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadLoginCards = _ => cards, ReadTabs = (_, _) => tabs, ReadHostStatus = (_, _) => host, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null }));
        var state = app.Service<IElectronState>();

        var tabsSlice = await UiHostLoginCardsTests.Published<TabsSlice>(state, OrchestratorStatePaths.Tabs, s => s.Logins.Count == 1);
        var stats = await UiHostLoginCardsTests.Published<HostStatsSlice>(state, OrchestratorStatePaths.HostStats, s => s.Drives.Count == 1);
        var billing = await UiHostLoginCardsTests.Published<BillingSlice>(state, OrchestratorStatePaths.Billing, s => s.Mode is not null);

        Assert.Multiple(() =>
        {
            Assert.That(tabsSlice.Logins.Single().Tabs.Single().Id, Is.EqualTo("s-1"));
            Assert.That((stats.Drives.Single().Root, stats.RamUsedPercent, stats.AllocatePaused), Is.EqualTo(("C:\\", (double?)55, true)));
            Assert.That(stats.ConnectedMembers, Is.EqualTo(new[] { "amy@example.com" }));
            Assert.That((billing.Mode, billing.IsOnApiKey), Is.EqualTo((BillingModes.Api, true)));
        });
    }
}
