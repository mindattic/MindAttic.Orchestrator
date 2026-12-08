using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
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
    private const string Token = "FIXTURE_TOKEN_not_a_secret_0123456789abcdef";

    [Test]
    public async Task The_kit_host_is_wired_as_Orchestrators_and_answers_hello_on_ui()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        UiHostStartup.Configure(builder, new UiHostOptions(TimeSpan.FromMinutes(10)));
        builder.Services.AddSingleton(LaunchToken.FromValue(Token));
        await using var app = builder.Build();
        Assume.That(app.Services.GetRequiredService<IElectronHostInfo>().IsPrimary, Is.True, "a UiHost is already running on this machine");
        app.MapElectronHost();
        await app.StartAsync();

        var options = app.Services.GetRequiredService<ElectronHostOptions>();
        Assert.Multiple(() =>
        {
            Assert.That(options.AppName, Is.EqualTo("Orchestrator"));
            Assert.That(options.Path, Is.EqualTo("/ui"));
            Assert.That(options.UseMindAtticLog, Is.False, "UiHost logs through OrchestratorLog");
            Assert.That(options.SingleInstance, Is.True);
            Assert.That(options.IdleExitAfter, Is.EqualTo(TimeSpan.FromMinutes(10)));
        });

        using var socket = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ui"), CancellationToken.None);
        var hello = $$$"""{"jsonrpc":"2.0","id":1,"method":"session.hello","params":{"token":"{{{Token}}}","protocolVersion":1,"client":"electron-bridge","clientVersion":"1.0.0","capabilities":["state"]}}""";
        await socket.SendAsync(Encoding.UTF8.GetBytes(hello), WebSocketMessageType.Text, true, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[64 * 1024];
        var received = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.That(received.MessageType, Is.EqualTo(WebSocketMessageType.Text));
        var reply = JsonNode.Parse(buffer.AsSpan(0, received.Count))!.AsObject();
        Assert.That(reply["result"], Is.Not.Null, reply.ToJsonString());

        await app.StopAsync();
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
