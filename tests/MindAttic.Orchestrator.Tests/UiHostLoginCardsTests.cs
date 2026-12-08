using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using ChartsSlice = MindAttic.Orchestrator.Ui.Contract.ChartsSlice;
using CoreLogins = MindAttic.Orchestrator.Ui.Dashboard.Logins;
using LoginsSlice = MindAttic.Orchestrator.Ui.Contract.LoginsSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the login cards and charts itself (M.ORCH-T4020): UiHost, with no WPF, publishes the logins and charts slices
/// from what its <see cref="DashboardModel"/> reads, each login's roster reading, lock and own cutoffs included.
/// </summary>
public sealed class UiHostLoginCardsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task UiHost_publishes_the_logins_and_charts_from_a_fixture_store()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var read = Fixture(now);
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => read }));
        var state = host.Service<IElectronState>();

        var logins = await Published<LoginsSlice>(state, OrchestratorStatePaths.Logins, s => s.Logins.Count == 2);
        var charts = await Published<ChartsSlice>(state, OrchestratorStatePaths.Charts, s => s.Charts.Count == 2);

        var ann = logins.Logins.Single(c => c.Email == "ann@example.com");
        var bob = logins.Logins.Single(c => c.Email == "bob@example.com");
        Assert.Multiple(() =>
        {
            Assert.That((ann.DisplayName, ann.Color, ann.SignedIn, ann.Locked, ann.Off), Is.EqualTo(("Ann", "#112233", true, false, false)));
            Assert.That((ann.FiveHour.Used, ann.Weekly.Used, ann.Billing, ann.Org), Is.EqualTo(((double?)12, (double?)40, "Max", "MindAttic")));
            Assert.That((bob.Locked, bob.Off, bob.Weekly.Used, bob.Billing), Is.EqualTo((true, true, (double?)75, "Pro")));
            var bobChart = charts.Charts.Single(c => c.Email == "bob@example.com");
            Assert.That((bobChart.FiveHourCutoffPercent, bobChart.WeeklyCutoffPercent), Is.EqualTo((95, 70)));
            Assert.That(charts.Charts.Single(c => c.Email == "ann@example.com").FiveHour, Is.Not.Null);
        });
    }

    /// <summary>Ann on the global login and Bob locked past his own weekly cutoff, as of <paramref name="now"/>.</summary>
    internal static CoreLogins.LoginCardsRead Fixture(DateTime now) =>
        new(
        new Snapshot(now, [], []) { Account = "acct-ann", GlobalEmail = "ann@example.com" },
        [new LoginTab(null, "Ann", "ann's own seat", "#112233"), new LoginTab("bob@example.com", "Bob", "bob's login", "#445566")],
        [
            new AccountRow { Account = "acct-ann", Email = "ann@example.com", Plan = "Max", Org = "MindAttic", FiveHourPercent = 12,
                FiveHourResetUtc = now.AddHours(2), WeekPercent = 40, WeekResetUtc = now.AddDays(3), ReadUtc = now },
            new AccountRow { Account = "acct-bob", Email = "bob@example.com", Plan = "Pro", FiveHourPercent = 5,
                FiveHourResetUtc = now.AddHours(1), WeekPercent = 75, WeekResetUtc = now.AddDays(2), ReadUtc = now },
        ],
        new OrchestratorSettings(),
        [new UsageCutoff { Email = "bob@example.com", WeeklyPercent = 70, FiveHourPercent = 95 }],
        [],
        [new LoginLock { Email = "bob@example.com", SinceUtc = now }],
        new Dictionary<string, string>(),
        null);

    internal static async Task<T> Published<T>(IElectronState state, string path, Func<T, bool> done) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            if (state.Get<T>(path) is { } slice && done(slice)) return slice;
            if (DateTime.UtcNow > until) Assert.Fail($"{path} was never published");
            await Task.Delay(20);
        }
    }
}
