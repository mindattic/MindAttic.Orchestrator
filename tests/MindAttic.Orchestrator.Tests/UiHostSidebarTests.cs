using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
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
                { ReadLoginCards = _ => read }));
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
}
