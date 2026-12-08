using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A peer machine's CLI opened as a tab here streams through that machine's gateway (M.ORCH-T4128): its session id and
/// whether to only watch come from the tab and the last mesh read, a tab of this machine isn't one, and every failure to reach it
/// is an IOException, which the terminal socket answers with "no such session".</summary>
[TestFixture]
public sealed class PeerTabStreamTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel(bool? canInteract = null)
    {
        var dir = temps.New();
        WallSession[] sessions = canInteract is { } can
            ? [new() { Key = "Omni/s-1", Gateway = "Omni", Person = "ann", Id = "s-1", CanInteract = can }] : [];
        var read = new MeshDashboardRead("here-pc", [], ["here-pc", "Omni"], [], [new WallSource("Omni", "ann", true, null, sessions)],
            new Dictionary<string, string?>(), [], 120, false, DateTime.UtcNow, 300, false, 60, [], "");
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = _ => read,
        };
        model.Store.SaveSettings(new OrchestratorSettings { Gateway = new GatewaySettings { Remotes = [new GatewayRemote { Name = "Omni", Url = "https://omni:7443" }] } });
        model.MeshFeed.Tick();
        model.Tabs.Put("a@b.com", Tab("local-1", null));
        model.Tabs.Put("a@b.com", Tab("Omni/s-1", "Omni"));
        model.Tabs.Put("a@b.com", Tab("Elsewhere/s-9", "Elsewhere"));
        return model;
    }

    private static TabEntry Tab(string id, string? node) => new(id, TabKind.Terminal, "CLI", TabState.Idle, null, "", Node: node);

    private sealed class Owner : IDisposable
    {
        public void Dispose() { }
    }

    [Test]
    public void A_tab_of_this_machine_and_an_unknown_tab_are_not_peer_tabs()
    {
        var model = NewModel();

        Assert.That(PeerTabStream.Of(model, "local-1"), Is.Null);
        Assert.That(PeerTabStream.Of(model, "nope"), Is.Null);
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void A_peer_tab_names_its_gateway_and_session_and_watches_unless_it_may_type(bool canInteract, bool watch)
    {
        var target = PeerTabStream.Of(NewModel(canInteract), "omni/s-1");

        Assert.That((target?.Remote.Name, target?.SessionId, target?.Watch), Is.EqualTo(("Omni", "s-1", watch)));
    }

    [Test]
    public void A_peer_tab_the_last_read_doesnt_list_takes_its_session_from_its_id_and_only_watches()
    {
        var target = PeerTabStream.Of(NewModel(), "Omni/s-1");

        Assert.That((target?.SessionId, target?.Watch), Is.EqualTo(("s-1", true)));
    }

    [Test]
    public void A_machine_with_no_gateway_paired_here_cant_be_reached()
    {
        var model = NewModel();

        Assert.That(() => PeerTabStream.Of(model, "Elsewhere/s-9"), Throws.InstanceOf<IOException>());
    }

    [Test]
    public async Task Connect_opens_a_peer_tabs_stream_and_leaves_this_machines_tab_alone()
    {
        var model = NewModel(canInteract: true);
        var asked = new List<string>();
        Task<PeerTabStream.Opened> Connect(PeerTabStream.Target t, CancellationToken ct)
        {
            asked.Add($"{t.Remote.Name} {t.SessionId} {t.Watch}");
            return Task.FromResult(new PeerTabStream.Opened(new MemoryStream([7]), new Owner()));
        }

        var local = await PeerTabStream.ConnectAsync(model, "local-1", CancellationToken.None, Connect);
        var peer = await PeerTabStream.ConnectAsync(model, "Omni/s-1", CancellationToken.None, Connect);

        Assert.That(local, Is.Null);
        Assert.That(peer?.Stream.ReadByte(), Is.EqualTo(7));
        Assert.That(asked, Is.EqualTo(new[] { "Omni s-1 False" }));
    }

    [Test]
    public void A_gateway_that_fails_is_an_io_failure_and_a_cancel_stays_a_cancel()
    {
        var model = NewModel(canInteract: true);

        Assert.That(async () => await PeerTabStream.ConnectAsync(model, "Omni/s-1", CancellationToken.None,
            (_, _) => Task.FromException<PeerTabStream.Opened>(new InvalidOperationException("refused"))),
            Throws.InstanceOf<IOException>().With.Message.EqualTo("refused"));
        Assert.That(async () => await PeerTabStream.ConnectAsync(model, "Omni/s-1", CancellationToken.None,
            (_, _) => Task.FromException<PeerTabStream.Opened>(new OperationCanceledException())),
            Throws.InstanceOf<OperationCanceledException>());
    }
}
