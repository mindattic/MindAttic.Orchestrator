using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Every peer CLI a mesh read lists is opened as a tab here unasked while MeshMirrorPeerTabs is on (M.ORCH-T4181): only
/// the other members' running CLIs, never twice, and one closed here stays closed until it is opened again or gone from its
/// machine's list.</summary>
[TestFixture]
public sealed class PeerMirrorTabsTests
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

    private static WallSession Session(string gateway, string id, bool menu = false, string state = Term.TermSessionStates.Running) => new()
    {
        Key = TeamWall.KeyOf(gateway, id), Gateway = gateway, Person = "Ada", Id = id, Login = "a@b.com", Repo = "Repo", IsMenu = menu, State = state,
    };

    private static MeshDashboardRead Read(bool mirror, string[] members, params WallSource[] sources) =>
        new("Here", [], members, [], sources, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase), [], 60, false, DateTime.UtcNow, 60, mirror, 30, [], "");

    private static WallSource Source(string gateway, params WallSession[] sessions) => new(gateway, "Ada", true, null, sessions);

    private static string[] Ids(DashboardModel model) => [.. model.Tabs.Slice().Logins.SelectMany(l => l.Tabs).Select(t => t.Id)];

    [Test]
    public void Each_running_cli_of_another_member_opens_once_under_its_login()
    {
        var model = NewModel();
        var read = Read(true, ["Here", "Omni"], Source("Omni", Session("Omni", "s1"), Session("Omni", "s2")));

        var first = PeerCommands.Mirror(model, read);
        var second = PeerCommands.Mirror(model, read);

        var tab = model.Tabs.Get("Omni/s1");
        Assert.Multiple(() =>
        {
            Assert.That((first, second), Is.EqualTo((2, 0)));
            Assert.That(Ids(model), Is.EquivalentTo(new[] { "Omni/s1", "Omni/s2" }));
            Assert.That(model.Tabs.LoginOf("Omni/s1"), Is.EqualTo("a@b.com"));
            Assert.That((tab?.Node, tab?.Repo), Is.EqualTo(("Omni", "Repo")));
        });
    }

    [Test]
    public void Nothing_opens_with_the_setting_off()
    {
        var model = NewModel();

        var opened = PeerCommands.Mirror(model, Read(false, ["Here", "Omni"], Source("Omni", Session("Omni", "s1"))));

        Assert.That(opened, Is.Zero);
        Assert.That(Ids(model), Is.Empty);
    }

    [Test]
    public void A_menu_an_ended_cli_this_machine_and_a_machine_outside_the_mesh_are_left_out()
    {
        var model = NewModel();
        var read = Read(true, ["Here", "Omni"],
            Source("Omni", Session("Omni", "menu", menu: true), Session("Omni", "done", state: "exited"), Session("Omni", "s1")),
            Source("Here", Session("Here", "own")),
            Source("Stranger", Session("Stranger", "s9")));

        PeerCommands.Mirror(model, read);

        Assert.That(Ids(model), Is.EqualTo(new[] { "Omni/s1" }));
    }

    [Test]
    public void One_closed_here_stays_closed_until_it_is_opened_again()
    {
        var model = NewModel();
        var read = Read(true, ["Here", "Omni"], Source("Omni", Session("Omni", "s1")));
        PeerCommands.Mirror(model, read);

        var closed = TabActions.Close(model.Tabs, "Omni/s1");
        var afterClose = PeerCommands.Mirror(model, read);
        var stillClosed = Ids(model);
        var reopened = PeerCommands.Open(model, new OpenPeerTabCommand("Omni", "s1"), read.Sources);

        Assert.Multiple(() =>
        {
            Assert.That(closed, Is.True);
            Assert.That(afterClose, Is.Zero);
            Assert.That(stillClosed, Is.Empty);
            Assert.That(reopened, Is.True);
            Assert.That(model.Tabs.Peers.WasClosed("Omni/s1"), Is.False);
            Assert.That(Ids(model), Is.EqualTo(new[] { "Omni/s1" }));
        });
    }

    [Test]
    public void One_closed_here_may_open_again_once_its_machine_answered_without_it()
    {
        var model = NewModel();
        var read = Read(true, ["Here", "Omni"], Source("Omni", Session("Omni", "s1")));
        PeerCommands.Mirror(model, read);
        TabActions.Close(model.Tabs, "Omni/s1");

        PeerCommands.Mirror(model, Read(true, ["Here", "Omni"], Source("Omni")));
        var opened = PeerCommands.Mirror(model, read);

        Assert.That(opened, Is.EqualTo(1));
        Assert.That(Ids(model), Is.EqualTo(new[] { "Omni/s1" }));
    }
}
