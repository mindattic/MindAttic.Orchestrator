using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A CLI tab's close and rename run in Core (M.ORCH-T4034): a UiHost with no WPF closes and renames a tab from a fixture
/// and the tabs slice shows it; a host that won't end, or a peer machine's tab, keeps its tab.</summary>
[TestFixture]
public sealed class TabActionsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
        model.Tabs.Put("a@b.com", Tab("t4034-local"));
        model.Tabs.Put("a@b.com", Tab("t4034-peer") with { Node = "other-pc" });
        return model;
    }

    private static TabEntry Tab(string id) => new(id, TabKind.Terminal, "CLI", TabState.Idle, null, "", null, null, null);

    private static IEnumerable<string> Ids(DashboardModel model) => model.Tabs.Slice().Logins.SelectMany(l => l.Tabs).Select(t => t.Id);

    [Test]
    public async Task Rename_sets_the_title_the_tabs_slice_shows()
    {
        var model = NewModel();

        var outcome = await model.Commands.InvokeAsync(RenameTabCommand.Name, new RenameTabCommand("t4034-local", "  Builds  "));

        Assert.That(outcome.Ok, Is.True);
        Assert.That(model.Tabs.Slice().Logins.Single().Tabs.Single(t => t.Id == "t4034-local").Title, Is.EqualTo("Builds"));
    }

    [Test]
    public async Task Reorder_moves_a_tab_among_its_logins_tabs()
    {
        var model = NewModel();

        var moved = await model.Commands.InvokeAsync(ReorderTabCommand.Name, new ReorderTabCommand("t4034-peer", Before: "t4034-local"));

        Assert.That(moved.Ok, Is.True);
        Assert.That(Ids(model), Is.EqualTo(new[] { "t4034-peer", "t4034-local" }));
        Assert.That(TabActions.Reorder(model.Tabs, "t4034-local", afterTabId: "no-such-tab"), Is.False);
    }

    [Test]
    public async Task Close_drops_a_tab_whose_session_is_gone()
    {
        var model = NewModel();

        var outcome = await model.Commands.InvokeAsync(CloseTabCommand.Name, new CloseTabCommand("t4034-local"));

        Assert.That(outcome.Ok, Is.True);
        Assert.That(Ids(model), Is.EqualTo(new[] { "t4034-peer" }));
    }

    [Test]
    public void Close_ends_the_session_then_drops_the_tab_and_keeps_it_when_the_host_stays()
    {
        var model = NewModel();
        var session = new TermSessionRecord { Id = "t4034-local", HostPid = 1 };
        var killed = new List<string>();

        Assert.That(TabActions.Close(model.Tabs, "t4034-local", _ => session, s => { killed.Add(s.Id); return false; }), Is.False);
        Assert.That(Ids(model), Does.Contain("t4034-local"));

        Assert.That(TabActions.Close(model.Tabs, "t4034-local", _ => session, s => { killed.Add(s.Id); return true; }), Is.True);
        Assert.That((Ids(model).Contains("t4034-local"), killed.Count), Is.EqualTo((false, 2)));
    }

    [Test]
    public void A_peer_machines_tab_and_an_unknown_tab_are_not_closed_here()
    {
        var model = NewModel();

        Assert.That(TabActions.Close(model.Tabs, "t4034-peer", _ => null, _ => true), Is.False);
        Assert.That(TabActions.Close(model.Tabs, "nope", _ => null, _ => true), Is.False);
        Assert.That(Ids(model), Does.Contain("t4034-peer"));
    }

    [Test]
    public async Task Restart_names_the_sessions_host_else_its_folder_and_never_a_peers_tab()
    {
        var model = NewModel();
        var asked = new List<string>();
        Task<Sessions.AccountMoveResult> Restart(string target)
        {
            asked.Add(target);
            return Task.FromResult(new Sessions.AccountMoveResult(true, "restarting"));
        }

        Assert.That(await TabActions.RestartAsync(model.Tabs, "t4034-local", _ => new TermSessionRecord { Id = "t4034-local", HostPid = 42 }, Restart), Is.True);
        Assert.That(await TabActions.RestartAsync(model.Tabs, "t4034-local", _ => new TermSessionRecord { Id = "t4034-local", Cwd = @"D:\Repo" }, Restart), Is.True);
        Assert.That(await TabActions.RestartAsync(model.Tabs, "t4034-local", _ => null, Restart), Is.False);
        Assert.That(await TabActions.RestartAsync(model.Tabs, "t4034-peer", _ => new TermSessionRecord { HostPid = 7 }, Restart), Is.False);
        Assert.That(await TabActions.RestartAsync(model.Tabs, "t4034-local", _ => new TermSessionRecord { HostPid = 42 },
            _ => Task.FromResult(new Sessions.AccountMoveResult(false, "not in a Launcher tab"))), Is.False);
        Assert.That(asked, Is.EqualTo(new[] { "42", @"D:\Repo" }));
    }
}
