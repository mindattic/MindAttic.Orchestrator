using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;
using SidebarSlice = MindAttic.Orchestrator.Ui.Contract.SidebarSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core builds the sidebar itself (M.ORCH-T4021): UiHost, with no WPF, publishes this machine's section from the login cards Core
/// worked out, each login with its sign-in, lock and off state.
/// </summary>
public sealed class UiHostSidebarTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task UiHost_publishes_this_machines_sidebar_from_Core_inputs()
    {
        var dir = temps.New();
        var read = UiHostLoginCardsTests.Fixture(DateTime.UtcNow);
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => read }));
        var state = host.Service<IElectronState>();

        var sidebar = await UiHostLoginCardsTests.Published<SidebarSlice>(state, OrchestratorStatePaths.Sidebar,
            s => s.Machines.Count == 1 && s.Machines[0].Logins.Count == 2);

        var here = sidebar.Machines.Single();
        var bob = here.Logins.Single(l => l.Email == "bob@example.com");
        Assert.Multiple(() =>
        {
            Assert.That(here.IsThis, Is.True);
            Assert.That(here.Logins.Select(l => l.Name), Is.EqualTo(new[] { "Ann", "Bob" }));
            Assert.That((bob.SignedInThere, bob.Locked, bob.Off, bob.CanAdd), Is.EqualTo((true, true, true, false)));
            Assert.That(here.Logins.Single(l => l.Email == "ann@example.com").CanAdd, Is.True);
        });
    }

    [Test]
    public async Task UiHost_publishes_another_machines_section_from_Cores_mesh_read()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var read = UiHostLoginCardsTests.Fixture(now);
        var mesh = new MeshDashboardRead("here-pc", [new MeshLogins.Row("far-pc", "cat@example.com", true, now)], ["here-pc", "far-pc"], [], [],
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["far-pc"] = "FarBox" }, [], 120, false, now, 300, false, 60, [], "");
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = _ => mesh, FollowStatus = static (_, _) => Task.CompletedTask, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => read }));
        var state = host.Service<IElectronState>();

        var sidebar = await UiHostLoginCardsTests.Published<SidebarSlice>(state, OrchestratorStatePaths.Sidebar, s => s.Machines.Count == 2);

        var far = sidebar.Machines[1];
        Assert.Multiple(() =>
        {
            Assert.That((sidebar.Machines[0].IsThis, sidebar.Machines[0].NodeId), Is.EqualTo((true, "here-pc")));
            Assert.That((far.IsThis, far.NodeId, far.Name), Is.EqualTo((false, "far-pc", "FarBox")));
            Assert.That(far.Logins.Select(l => (l.Email, l.SignedInThere)), Is.EqualTo(new[] { ("cat@example.com", true) }));
        });
    }
}
