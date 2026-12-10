using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Components.Electron.Host;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.UiHost;
using HostInstruction = MindAttic.Orchestrator.Ui.Contract.HostInstruction;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// The generated contract on UiHost (M.ORCH-T3789, M.ORCH-T3645): <c>host.info</c> round-trips from the host's state store over
/// <c>/ui</c> into the generated <see cref="HostInfo"/> record, a command Core runs round-trips into the generated record, a refusal
/// answers the typed refusal and a command only the WPF host runs answers the typed not-available error.
/// </summary>
public sealed class UiHostContractTests
{
    private readonly TempDirs temps = new();

    [Test]
    public async Task Host_info_round_trips_over_ui_into_the_generated_record()
    {
        await using var host = await UiHostTestHost.StartAsync(temps);
        using var socket = await UiHostTestHost.HelloAsync(host);

        await ElectronTestHost.SendAsync(socket, """{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"paths":["host.info"]}}""");
        var snapshot = await UiHostTestHost.ReceiveAsync(socket, frame => (string?)frame["method"] == "state.snapshot");
        var info = snapshot["params"]!["value"].Deserialize<HostInfo>(HostJson.Options);

        Assert.Multiple(() =>
        {
            Assert.That((string?)snapshot["params"]!["path"], Is.EqualTo(OrchestratorStatePaths.HostInfo));
            Assert.That(info, Is.Not.Null);
            Assert.That(info!.Machine, Is.EqualTo(Environment.MachineName));
            Assert.That(info.NodeId, Is.EqualTo(HostInfoService.LocalNodeId()));
            Assert.That(info.AppVersion, Does.Match(@"^v\d+$"));
#if DEBUG
            Assert.That(info.Build, Is.EqualTo(BuildKind.Debug));
#else
            Assert.That(info.Build, Is.EqualTo(BuildKind.Release));
#endif
            Assert.That(info.UptimeSeconds, Is.GreaterThanOrEqualTo(0));
            Assert.That(info, Is.EqualTo(host.Service<IElectronState>().Get<HostInfo>(OrchestratorStatePaths.HostInfo)));
            Assert.That(JsonSerializer.SerializeToNode(info, HostJson.Options)!.AsObject().Select(p => p.Key),
                Is.EquivalentTo(new[] { "machine", "nodeId", "appVersion", "build", "uptimeSeconds", "capabilities", "shells" }));
        });
    }

    [Test]
    public void Host_info_counts_uptime_from_the_host_start_and_names_the_version_by_its_major()
    {
        var start = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var info = HostInfoService.Build("node-1", new Version(836, 0, 0, 0), start, start.AddMinutes(2), MindAttic.Orchestrator.Platform.OsKind.Windows, []);
        Assert.Multiple(() =>
        {
            Assert.That(info.NodeId, Is.EqualTo("node-1"));
            Assert.That(info.AppVersion, Is.EqualTo("v836"));
            Assert.That(info.UptimeSeconds, Is.EqualTo(120));
        });
    }

    [Test]
    public void Host_info_lists_every_capability_on_windows_and_none_of_the_windows_only_ones_on_linux()
    {
        var start = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var windows = HostInfoService.Build("node-1", null, start, start, MindAttic.Orchestrator.Platform.OsKind.Windows, []);
        var linux = HostInfoService.Build("node-1", null, start, start, MindAttic.Orchestrator.Platform.OsKind.Linux, []);
        Assert.Multiple(() =>
        {
            Assert.That(windows.Capabilities, Is.EquivalentTo(new[] { "registry", "virtualDesktops", "desktopPin", "timelapse", "pagefile", "windowHygiene", "memberHosts" }));
            Assert.That(linux.Capabilities, Is.Empty);
        });
    }

    [Test]
    public void Host_info_lists_the_shells_its_termhost_offers_in_their_order()
    {
        var start = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var shells = new[] { new MindAttic.Orchestrator.Term.TermShell("zsh", "/bin/zsh"), new MindAttic.Orchestrator.Term.TermShell("bash", "/bin/bash") };
        var info = HostInfoService.Build("node-1", null, start, start, MindAttic.Orchestrator.Platform.OsKind.Linux, shells);
        Assert.That(info.Shells, Is.EqualTo(new[] { new HostShell("zsh", "/bin/zsh"), new HostShell("bash", "/bin/bash") }));
    }

    [Test]
    public async Task A_core_run_command_round_trips_over_ui_into_the_generated_record()
    {
        await using var host = await UiHostTestHost.StartAsync(temps);
        using var socket = await UiHostTestHost.HelloAsync(host);

        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdTicketsOpen}}}","params":{"id":"m.orch-t3645"}}""");
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 3);
        var instruction = reply["result"].Deserialize<HostInstruction>(HostJson.Options);

        Assert.That(instruction, Is.EqualTo(new HostInstruction(HostInstructionKind.OpenTicket, "M.ORCH-T3645")), reply.ToJsonString());
    }

    [Test]
    public async Task A_refused_command_answers_the_typed_refusal_with_cores_problems()
    {
        await using var host = await UiHostTestHost.StartAsync(temps);
        using var socket = await UiHostTestHost.HelloAsync(host);

        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdTicketsOpen}}}","params":{"id":"not a ticket"}}""");
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 3);

        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["error"]?["code"], Is.EqualTo(OrchestratorMethods.RefusedCode), reply.ToJsonString());
            Assert.That((string?)reply["error"]?["message"], Does.Contain("Not a ticket id"));
            Assert.That((string?)reply["error"]?["data"]?["method"], Is.EqualTo(OrchestratorMethodNames.CmdTicketsOpen));
            Assert.That(reply["error"]?["data"]?["problems"]?.AsArray().Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task A_command_only_the_wpf_host_runs_answers_not_available_here()
    {
        await using var host = await UiHostTestHost.StartAsync(temps);
        using var socket = await UiHostTestHost.HelloAsync(host);

        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdPlansToggle}}}","params":{}}""");
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 3);

        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["error"]?["code"], Is.EqualTo(OrchestratorMethods.NotAvailableHereCode), reply.ToJsonString());
            Assert.That((string?)reply["error"]?["message"], Does.Contain(OrchestratorMethodNames.CmdPlansToggle));
            Assert.That((string?)reply["error"]?["data"]?["method"], Is.EqualTo(OrchestratorMethodNames.CmdPlansToggle));
        });
    }

    [Test]
    public async Task The_main_windows_page_round_trips_over_ui_into_the_sessions_slice()
    {
        await using var host = await UiHostTestHost.StartAsync(temps);
        using var socket = await UiHostTestHost.HelloAsync(host);

        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdSessionsPage}}}","params":{"path":"/code/cli/abc","login":"ann@x"}}""");
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 3);
        Assert.That((bool?)reply["result"], Is.True, reply.ToJsonString());

        await ElectronTestHost.SendAsync(socket, """{"jsonrpc":"2.0","id":4,"method":"state.subscribe","params":{"paths":["sessions"]}}""");
        var snapshot = await UiHostTestHost.ReceiveAsync(socket, frame => (string?)frame["method"] == "state.snapshot");
        var value = snapshot["params"]!["value"]!;
        var slice = value.Deserialize<SessionsSlice>(HostJson.Options);

        Assert.Multiple(() =>
        {
            Assert.That((string?)snapshot["params"]!["path"], Is.EqualTo(OrchestratorStatePaths.Sessions));
            Assert.That(slice?.Page, Is.EqualTo(new SessionPage("/code/cli/abc", "ann@x")));
            Assert.That(value.AsObject().Select(p => p.Key), Is.EquivalentTo(new[] { "saving", "loading", "shown", "chosen", "page" }));
        });
    }

    [TearDown]
    public void TearDown() => temps.DeleteAll();
}
