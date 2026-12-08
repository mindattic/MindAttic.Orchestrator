using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Opening another mesh machine's CLI as a tab here runs in Core (M.ORCH-T4126): under the login it runs on there, its node
/// the gateway; refused for a session the mesh read doesn't list and for a machine with no gateway here; and the opened tab is kept
/// while its gateway lists the CLI or can't be reached.</summary>
[TestFixture]
public sealed class PeerOpenTabTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = static _ => null,
        };
        model.Store.SaveSettings(new OrchestratorSettings { Gateway = new GatewaySettings { Remotes = [new GatewayRemote { Name = "Omni", Url = "https://omni:7443" }] } });
        return model;
    }

    private static WallSession Session(string gateway, string id) => new()
    {
        Key = TeamWall.KeyOf(gateway, id), Gateway = gateway, Person = "Ada", Id = id, Login = "a@b.com", Repo = "Repo",
    };

    private static WallSource Source(string gateway, bool online, params string[] ids) =>
        new(gateway, "Ada", online, online ? null : "unreachable", [.. ids.Select(id => Session(gateway, id))]);

    private static TabEntry Tab(string gateway, string id) =>
        new(TeamWall.KeyOf(gateway, id), TabKind.Terminal, id, TabState.Idle, null, "", Node: gateway);

    private static string[] Ids(IReadOnlyList<LoginTabs> logins) => [.. logins.SelectMany(l => l.Tabs).Select(t => t.Id)];

    [Test]
    public void The_command_is_run_by_core()
    {
        Assert.That(NewModel().Commands.Find(OpenPeerTabCommand.Name)?.Handled, Is.True);
    }

    [Test]
    public void A_listed_session_opens_under_its_login_with_the_gateway_as_its_node()
    {
        var model = NewModel();

        var opened = PeerCommands.Open(model, new OpenPeerTabCommand("omni", "s1"), [Source("Omni", true, "s1")]);

        var login = model.Tabs.Slice().Logins.Single();
        var tab = login.Tabs.Single();
        Assert.Multiple(() =>
        {
            Assert.That(opened, Is.True);
            Assert.That(login.Login, Is.EqualTo("a@b.com"));
            Assert.That((tab.Id, tab.Node, tab.Repo, tab.Kind), Is.EqualTo(("Omni/s1", "Omni", "Repo", TabKind.Terminal)));
            Assert.That(Ids(model.Tabs.Peers.Alive(null)), Is.EqualTo(new[] { "Omni/s1" }));
        });
    }

    [Test]
    public void An_unlisted_session_is_refused()
    {
        var model = NewModel();

        var opened = PeerCommands.Open(model, new OpenPeerTabCommand("Omni", "s2"), [Source("Omni", true, "s1")]);

        Assert.That(opened, Is.False);
        Assert.That(model.Tabs.Slice().Logins, Is.Empty);
        Assert.That(model.MeshFeed.Said, Is.Empty);
    }

    [Test]
    public void A_machine_with_no_gateway_here_is_refused_and_said_under_the_login()
    {
        var model = NewModel();

        var opened = PeerCommands.Open(model, new OpenPeerTabCommand("Laptop", "s1"), [Source("Laptop", true, "s1")]);

        Assert.That(opened, Is.False);
        Assert.That(model.Tabs.Slice().Logins, Is.Empty);
        Assert.That(model.MeshFeed.Said[SidebarRules.SaidKey("Laptop", "a@b.com")], Does.StartWith("Couldn't open Repo here: no gateway to "));
    }

    [Test]
    public void An_opened_tab_is_kept_while_its_gateway_lists_it_or_is_offline_and_dropped_once_it_answers_without_it()
    {
        var peers = new PeerTabSet();
        peers.Open("a@b.com", Tab("Omni", "s1"));
        peers.Open("a@b.com", Tab("Laptop", "s2"));

        var listed = Ids(peers.Alive([Source("Omni", true, "s1"), Source("Laptop", false)]));
        var gone = Ids(peers.Alive([Source("Omni", true), Source("Laptop", false)]));
        var after = Ids(peers.Alive(null));

        Assert.Multiple(() =>
        {
            Assert.That(listed, Is.EquivalentTo(new[] { "Omni/s1", "Laptop/s2" }));
            Assert.That(gone, Is.EqualTo(new[] { "Laptop/s2" }));
            Assert.That(after, Is.EqualTo(new[] { "Laptop/s2" }));
        });
    }
}
