using MindAttic.Components.Electron.Host;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost on the kit host (M.ORCH-T3643): Orchestrator's wiring (app name, <c>/ui</c>, no kit log database, the kit's single
/// instance and idle exit, M.ORCH-T3794) on an in-memory TestServer, a hello answered on <c>/ui</c> and the idle exit's setting.
/// </summary>
public sealed class UiHostStartupTests
{
    [Test]
    public async Task The_kit_host_is_wired_as_Orchestrators_and_answers_hello_on_ui()
    {
        await using var host = await UiHostTestHost.StartAsync();
        Assume.That(host.Service<IElectronHostInfo>().IsPrimary, Is.True, "a UiHost is already running on this machine");

        var options = host.Options;
        Assert.Multiple(() =>
        {
            Assert.That(options.AppName, Is.EqualTo("Orchestrator"));
            Assert.That(options.Path, Is.EqualTo("/ui"));
            Assert.That(options.UseMindAtticLog, Is.False, "UiHost logs through OrchestratorLog");
            Assert.That(options.SingleInstance, Is.True);
            Assert.That(options.IdleExitAfter, Is.EqualTo(TimeSpan.FromMinutes(10)));
        });

        var (socket, hello) = await host.HelloAsync(CallerRoles.Electron);
        using (socket)
        {
            Assert.That(hello, Is.Not.Null);
        }
    }

    [Test]
    public void The_idle_exit_comes_from_the_setting_within_its_range()
    {
        Assert.Multiple(() =>
        {
            Assert.That(UiHostOptions.From(new OrchestratorSettings()).IdleExit, Is.EqualTo(TimeSpan.FromMinutes(10)));
            Assert.That(UiHostOptions.From(new OrchestratorSettings { UiHostIdleExitMinutes = 25 }).IdleExit, Is.EqualTo(TimeSpan.FromMinutes(25)));
            Assert.That(UiHostOptions.From(new OrchestratorSettings { UiHostIdleExitMinutes = 0 }).IdleExit, Is.EqualTo(TimeSpan.FromMinutes(1)));
        });
    }
}
