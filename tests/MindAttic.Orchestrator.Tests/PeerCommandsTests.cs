using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Starting and stopping CLIs on another mesh machine run in Core (M.ORCH-T4061): through the gateway paired here, each
/// answer left under the login in MeshFeed.Said, and a machine with no gateway here refused.</summary>
[TestFixture]
public sealed class PeerCommandsTests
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

    private sealed class FakeGateway(List<string> ran, PeerStart answer) : PeerCommands.IPeerGateway
    {
        public Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct)
        {
            ran.Add($"start {repo} {login} {prompt}");
            return Task.FromResult(answer);
        }

        public Task<PeerStart> StopAsync(string sessionId, CancellationToken ct)
        {
            ran.Add($"stop {sessionId}");
            return Task.FromResult(answer);
        }

        public void Dispose() { }
    }

    [Test]
    public void Both_commands_are_run_by_core()
    {
        var commands = NewModel().Commands;

        Assert.That(new[] { StartOnPeerCommand.Name, StopOnPeerCommand.Name }.Select(n => commands.Find(n)?.Handled), Has.All.EqualTo(true));
    }

    [Test]
    public async Task A_start_and_a_stop_go_through_the_gateway_and_their_answers_stay_under_the_login()
    {
        var model = NewModel();
        var ran = new List<string>();

        var started = await PeerCommands.StartAsync(model, new StartOnPeerCommand("Omni", "a@b.com", "Repo", "go"), CancellationToken.None,
            _ => new FakeGateway(ran, new PeerStart(0, "started", "s1")));
        var startedLine = model.MeshFeed.Said[SidebarRules.SaidKey("Omni", "a@b.com")];
        var stopped = await PeerCommands.StopAsync(model, new StopOnPeerCommand("omni", "s1"), CancellationToken.None,
            _ => new FakeGateway(ran, new PeerStart(1, "it already ended")));

        Assert.Multiple(() =>
        {
            Assert.That((started, stopped), Is.EqualTo((true, false)));
            Assert.That(ran, Is.EqualTo(new[] { "start Repo a@b.com go", "stop s1" }));
            Assert.That(startedLine, Is.EqualTo(SidebarRules.SaidLine(false, "Repo", 0, "started")));
            Assert.That(model.MeshFeed.Said[SidebarRules.SaidKey("omni", "")], Is.EqualTo(SidebarRules.SaidLine(true, "s1", 1, "it already ended")));
        });
    }

    [Test]
    public async Task A_machine_with_no_gateway_paired_here_is_refused()
    {
        var model = NewModel();
        var ran = new List<string>();

        var started = await PeerCommands.StartAsync(model, new StartOnPeerCommand("Elsewhere", "a@b.com", "Repo"), CancellationToken.None,
            _ => new FakeGateway(ran, new PeerStart(0, "")));

        Assert.That(started, Is.False);
        Assert.That(ran, Is.Empty);
        Assert.That(model.MeshFeed.Said[SidebarRules.SaidKey("Elsewhere", "a@b.com")], Does.Contain("no gateway to Elsewhere"));
    }
}
