using MindAttic.Orchestrator.Sessions;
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
    public void An_unknown_tab_is_not_closed_here()
    {
        var model = NewModel();

        Assert.That(TabActions.Close(model.Tabs, "nope", _ => null, _ => true), Is.False);
        Assert.That(Ids(model), Does.Contain("t4034-peer"));
    }

    [Test]
    public void Closing_a_peer_machines_tab_drops_it_here_and_ends_nothing()
    {
        var model = NewModel();
        var peer = Tab("other-pc/t4131") with { Node = "other-pc" };
        model.Tabs.Peers.Open("a@b.com", peer);
        model.Tabs.Put("a@b.com", peer);
        var killed = new List<string>();

        var closed = TabActions.Close(model.Tabs, "other-pc/t4131", id => new TermSessionRecord { Id = id, HostPid = 1 }, s => { killed.Add(s.Id); return true; });

        Assert.That((closed, killed.Count), Is.EqualTo((true, 0)));
        Assert.That(Ids(model), Does.Not.Contain("other-pc/t4131"));
        Assert.That(model.Tabs.Peers.Alive(null), Is.Empty);
    }

    [Test]
    public async Task The_close_command_closes_a_peer_machines_tab()
    {
        var model = NewModel();

        var outcome = await model.Commands.InvokeAsync(CloseTabCommand.Name, new CloseTabCommand("t4034-peer"));

        Assert.That(outcome.Ok, Is.True);
        Assert.That(Ids(model), Is.EqualTo(new[] { "t4034-local" }));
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

    private DashboardModel NewMeshModel()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = static _ => null,
        };
        model.Store.SaveSettings(new OrchestratorSettings { Gateway = new GatewaySettings { Remotes = [new GatewayRemote { Name = "Omni", Url = "https://omni:7443" }] } });
        model.Tabs.Put("a@b.com", Tab("t4115-cli") with { Repo = "Repo" });
        return model;
    }

    private sealed class FakeGateway(List<string> ran, Func<PeerStart> answer) : PeerCommands.IPeerGateway
    {
        public Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ran.Add($"start {repo} {login}");
            return Task.FromResult(answer());
        }

        public Task<PeerStart> StopAsync(string sessionId, CancellationToken ct) => Task.FromResult(answer());

        public void Dispose() { }
    }

    [Test]
    public async Task A_move_to_another_machine_starts_the_cli_there_then_closes_the_tab_here()
    {
        var model = NewMeshModel();
        var ran = new List<string>();
        var closed = new List<string>();

        var moved = await TabActions.MoveToNodeAsync(model, new MoveTabCommand("t4115-cli", "c@d.com", "Omni"), CancellationToken.None,
            _ => new FakeGateway(ran, () => { Assert.That(closed, Is.Empty); return new PeerStart(0, "started", "s1"); }),
            id => { closed.Add(id); return model.Tabs.Close(id); });

        Assert.Multiple(() =>
        {
            Assert.That(moved, Is.True);
            Assert.That(ran, Is.EqualTo(new[] { "start Repo c@d.com" }));
            Assert.That(closed, Is.EqualTo(new[] { "t4115-cli" }));
            Assert.That(Ids(model), Is.Empty);
        });
    }

    [Test]
    public async Task A_tab_that_will_not_close_after_the_start_stays_and_the_move_still_counts()
    {
        var model = NewMeshModel();

        var moved = await TabActions.MoveToNodeAsync(model, new MoveTabCommand("t4115-cli", "c@d.com", "Omni"), CancellationToken.None,
            _ => new FakeGateway([], () => new PeerStart(0, "started", "s1")), _ => false);

        Assert.That(moved, Is.True);
        Assert.That(Ids(model), Does.Contain("t4115-cli"));
    }

    [Test]
    public async Task A_machine_that_refuses_throws_or_has_no_gateway_leaves_the_cli_here()
    {
        var model = NewMeshModel();
        var closed = new List<string>();
        bool Close(string id) { closed.Add(id); return true; }

        var refused = await TabActions.MoveToNodeAsync(model, new MoveTabCommand("t4115-cli", "c@d.com", "Omni"), CancellationToken.None,
            _ => new FakeGateway([], () => new PeerStart(1, "c@d.com is locked")), Close);
        var threw = await TabActions.MoveToNodeAsync(model, new MoveTabCommand("t4115-cli", "c@d.com", "Omni"), CancellationToken.None,
            _ => new FakeGateway([], () => throw new IOException("the link dropped")), Close);
        var unpaired = await TabActions.MoveToNodeAsync(model, new MoveTabCommand("t4115-cli", "c@d.com", "Elsewhere"), CancellationToken.None,
            _ => new FakeGateway([], () => new PeerStart(0, "started")), Close);

        Assert.Multiple(() =>
        {
            Assert.That((refused, threw, unpaired), Is.EqualTo((false, false, false)));
            Assert.That(closed, Is.Empty);
            Assert.That(Ids(model), Does.Contain("t4115-cli"));
        });
    }

    [Test]
    public void A_cancelled_move_to_another_machine_leaves_the_cli_here()
    {
        var model = NewMeshModel();
        var ran = new List<string>();
        var closed = new List<string>();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.That(async () => await TabActions.MoveToNodeAsync(model, new MoveTabCommand("t4115-cli", "c@d.com", "Omni"), cancel.Token,
            _ => new FakeGateway(ran, () => new PeerStart(0, "started")), id => { closed.Add(id); return true; }), Throws.InstanceOf<OperationCanceledException>());
        Assert.That((ran, closed), Is.EqualTo((new List<string>(), new List<string>())));
        Assert.That(Ids(model), Does.Contain("t4115-cli"));
    }

    [Test]
    public async Task Tabs_that_cannot_start_on_another_machine_are_refused_with_nothing_started()
    {
        var model = NewMeshModel();
        model.Tabs.Put("a@b.com", Tab("t4115-busy") with { Repo = "Repo", Status = TabState.Busy });
        model.Tabs.Put("a@b.com", Tab("t4115-asking") with { Repo = "Repo", Status = TabState.Asking });
        model.Tabs.Put("a@b.com", Tab("t4115-chat") with { Repo = "Repo", Kind = TabKind.Chat });
        model.Tabs.Put("a@b.com", Tab("t4115-peer") with { Repo = "Repo", Node = "other-pc" });
        model.Tabs.Put("a@b.com", Tab("t4115-no-repo"));
        var ran = new List<string>();
        var closed = new List<string>();
        Task<bool> Move(string tab, string? node = "Omni") => TabActions.MoveToNodeAsync(model, new MoveTabCommand(tab, "c@d.com", node), CancellationToken.None,
            _ => new FakeGateway(ran, () => new PeerStart(0, "started")), id => { closed.Add(id); return true; });

        var moved = new List<bool>();
        foreach (var tab in new[] { "t4115-busy", "t4115-asking", "t4115-chat", "t4115-peer", "t4115-no-repo", "no-such-tab" }) moved.Add(await Move(tab));
        moved.Add(await Move("t4115-cli", " "));

        Assert.Multiple(() =>
        {
            Assert.That(moved, Has.All.False);
            Assert.That((ran, closed), Is.EqualTo((new List<string>(), new List<string>())));
            Assert.That(Ids(model).Count(), Is.EqualTo(6));
        });
    }

    [Test]
    public async Task A_move_to_another_login_here_is_refused_for_a_tab_that_cannot_move()
    {
        var model = NewModel();

        var unknown = await model.Commands.InvokeAsync(MoveTabCommand.Name, new MoveTabCommand("no-such-tab", "c@d.com"));
        var peer = await model.Commands.InvokeAsync(MoveTabCommand.Name, new MoveTabCommand("t4034-peer", "c@d.com"));
        var notRunning = await model.Commands.InvokeAsync(MoveTabCommand.Name, new MoveTabCommand("t4034-local", "c@d.com"));

        Assert.That(new[] { unknown, peer, notRunning }.Select(o => o.ResultAs<bool>()), Has.All.False);
        Assert.That(Ids(model), Is.EqualTo(new[] { "t4034-local", "t4034-peer" }));
    }

    [Test]
    public void A_move_to_the_global_logins_email_names_the_global_target()
    {
        Sessions.MoveTarget[] targets = [new(null, ""), new("c@d.com", @"C:\logins\c"), new("g@h.com", @"C:\logins\g")];

        Assert.Multiple(() =>
        {
            Assert.That(TabActions.MoveEmail(targets, "E@F.com", "e@f.com"), Is.Null);
            Assert.That(TabActions.MoveEmail(targets, "e@f.com", "c@d.com"), Is.EqualTo("c@d.com"));
            Assert.That(TabActions.MoveEmail(targets, null, "c@d.com"), Is.EqualTo("c@d.com"));
            Assert.That(TabActions.MoveEmail(targets[1..], "e@f.com", "e@f.com"), Is.EqualTo("e@f.com"));
            Assert.That(TabActions.MoveEmail(targets, "g@h.com", "g@h.com"), Is.Null);
        });
    }
}
