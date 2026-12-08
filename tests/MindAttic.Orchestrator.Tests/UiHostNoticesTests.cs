using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;
using CoreNotices = MindAttic.Orchestrator.Ui.Dashboard.Notices;
using NoticesSlice = MindAttic.Orchestrator.Ui.Contract.NoticesSlice;
using WaitingSlice = MindAttic.Orchestrator.Ui.Contract.WaitingSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the waiting and notices slices itself (M.ORCH-T4055): UiHost, with no WPF, publishes the CLIs asking the person
/// and the status bar's notices from the login cards' read and a fixture of the rest.
/// </summary>
public sealed class UiHostNoticesTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public void Waiting_keys_are_the_asking_CLIs_here_and_on_online_peers()
    {
        var now = DateTime.UtcNow;
        TermSessionRecord[] sessions =
        [
            new() { Id = "s-1", StartedUtc = now },
            new() { Id = "s-2", StartedUtc = now },
            new() { Id = "s-3", State = TermSessionStates.Exited, StartedUtc = now },
        ];
        var badges = new Dictionary<string, TermActivityEntry>
        {
            ["s-1"] = new(TermActivity.Asking, 0), ["s-2"] = new(TermActivity.Busy, 0), ["s-3"] = new(TermActivity.Asking, 0),
        };
        static WallSession Peer(string gateway, string id, string? activity) =>
            new() { Key = $"{gateway}/{id}", Gateway = gateway, Person = "ann", Id = id, Activity = activity };
        var mesh = new MeshDashboardRead("here-pc", [], ["here-pc", "far-pc", "off-pc"], [],
            [
                new WallSource("far-pc", "ann", true, null, [Peer("far-pc", "p-1", TermActivity.Asking), Peer("far-pc", "p-2", TermActivity.Idle)]),
                new WallSource("off-pc", "ann", false, null, [Peer("off-pc", "p-3", TermActivity.Asking)]),
                new WallSource("stranger", "ann", true, null, [Peer("stranger", "p-4", TermActivity.Asking)]),
            ],
            new Dictionary<string, string?>(), [], 120, false, now, 300, false, 60, [], "");

        var keys = CoreNotices.NoticesFeed.WaitingKeys(sessions, badges, mesh);

        Assert.That(keys, Is.EqualTo(new[] { "s-1", "far-pc/p-1" }));
    }

    [Test]
    public void Notices_are_gathered_red_first_as_the_status_bar_lists_them()
    {
        var notices = CoreNotices.StatusNotices.Gather(new(["The ticket file couldn't be read"], "", "", "", "", "Schema behind",
            CoreNotices.StatusNotices.MeshUiOfflineLine(true), "", "", "", [], []));

        Assert.That(notices.Select(n => (n.IsError, n.Text, n.Id)), Is.EqualTo(new[]
        {
            (true, "1 problem reading the workspace", "workspace"),
            (false, "Schema behind", "mesh-schema"),
            (false, CoreNotices.StatusNotices.MeshUiOfflineLine(true), "mesh-ui-offline"),
        }));
    }

    [Test]
    public async Task UiHost_publishes_the_waiting_and_notices_from_Core_inputs()
    {
        var dir = temps.New();
        var cards = UiHostLoginCardsTests.Fixture(DateTime.UtcNow);
        var read = new CoreNotices.NoticesRead([new(true, "Disk full", "Free some space", "disk-hold"), new(false, "Schema behind", "", "mesh-schema")],
            ["s-1", "far-pc/p-1"]);
        await using var app = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            {
                ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadLoginCards = _ => cards,
                ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = (_, _) => read, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null,
            }));
        var state = app.Service<IElectronState>();

        var waiting = await UiHostLoginCardsTests.Published<WaitingSlice>(state, OrchestratorStatePaths.Waiting, s => s.Keys.Count == 2);
        var notices = await UiHostLoginCardsTests.Published<NoticesSlice>(state, OrchestratorStatePaths.Notices, s => s.Notices.Count == 2);

        Assert.Multiple(() =>
        {
            Assert.That(waiting.Keys, Is.EquivalentTo(new[] { "s-1", "far-pc/p-1" }));
            Assert.That(waiting.Text, Is.EqualTo("2 waiting"));
            Assert.That((notices.Notices[0].Id, notices.CountText, notices.Level), Is.EqualTo(("disk-hold", "2", "error")));
        });
    }
}
