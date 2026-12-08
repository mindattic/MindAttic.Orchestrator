using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;
using TabsSlice = MindAttic.Orchestrator.Ui.Contract.TabsSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost hosts one <see cref="DashboardModel"/> (M.ORCH-T3771): built over the registered settings store and options, started
/// with the host and stopped at exit, and its own slice published at <c>dashboard</c> beside <c>tabs</c>.
/// </summary>
public sealed class UiHostDashboardModelTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task The_model_runs_with_the_host_over_its_store_and_options()
    {
        var dir = temps.New();
        var store = new JsonStore(Path.Combine(dir, "store"));
        var options = new OrchestratorOptions { WorkspaceRoot = dir };
        await using var host = await UiHostTestHost.StartAsync(builder =>
        {
            builder.Services.AddSingleton(store);
            builder.Services.AddSingleton(options);
        });
        var model = host.Service<DashboardModel>();
        var state = host.Service<IElectronState>();

        Assert.Multiple(() =>
        {
            Assert.That(model.IsRunning, Is.True);
            Assert.That(model.Store, Is.SameAs(store));
            Assert.That(model.Aggregator.Options, Is.SameAs(options));
            Assert.That(state.Get<DashboardSlice>(OrchestratorStatePaths.Dashboard), Is.EqualTo(new DashboardSlice(MeshUiOffline: false)));
            Assert.That(state.Get<TabsSlice>(OrchestratorStatePaths.Tabs), Is.Not.Null);
        });

        await host.App.StopAsync();
        Assert.That(model.IsRunning, Is.False);
    }
}
