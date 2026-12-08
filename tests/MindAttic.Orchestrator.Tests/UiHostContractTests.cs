using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// The generated contract on UiHost (M.ORCH-T3789): <c>host.info</c> round-trips from the host's state store over <c>/ui</c> into
/// the generated <see cref="HostInfo"/> record, and a contract command this host doesn't carry out yet answers the typed error.
/// </summary>
public sealed class UiHostContractTests
{
    private const string Token = "FIXTURE_TOKEN_not_a_secret_0123456789abcdef";

    [Test]
    public async Task Host_info_round_trips_over_ui_into_the_generated_record()
    {
        await using var app = await StartAsync();
        using var socket = await ConnectAsync(app);

        await SendAsync(socket, """{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"paths":["host.info"]}}""");
        var snapshot = await ReceiveAsync(socket, frame => (string?)frame["method"] == "state.snapshot");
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
            Assert.That(info, Is.EqualTo(app.Services.GetRequiredService<IElectronState>().Get<HostInfo>(OrchestratorStatePaths.HostInfo)));
            Assert.That(JsonSerializer.SerializeToNode(info, HostJson.Options)!.AsObject().Select(p => p.Key),
                Is.EquivalentTo(new[] { "machine", "nodeId", "appVersion", "build", "uptimeSeconds" }));
        });

        await app.StopAsync();
    }

    [Test]
    public void Host_info_counts_uptime_from_the_host_start_and_names_the_version_by_its_major()
    {
        var start = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var info = HostInfoService.Build("node-1", new Version(836, 0, 0, 0), start, start.AddMinutes(2));
        Assert.Multiple(() =>
        {
            Assert.That(info.NodeId, Is.EqualTo("node-1"));
            Assert.That(info.AppVersion, Is.EqualTo("v836"));
            Assert.That(info.UptimeSeconds, Is.EqualTo(120));
        });
    }

    [Test]
    public async Task A_command_not_carried_out_here_yet_answers_the_typed_error()
    {
        await using var app = await StartAsync();
        using var socket = await ConnectAsync(app);

        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdPlansToggle}}}","params":{}}""");
        var reply = await ReceiveAsync(socket, frame => (int?)frame["id"] == 3);

        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["error"]?["code"], Is.EqualTo(OrchestratorMethods.NotImplementedHereCode), reply.ToJsonString());
            Assert.That((string?)reply["error"]?["data"]?["method"], Is.EqualTo(OrchestratorMethodNames.CmdPlansToggle));
        });

        await app.StopAsync();
    }

    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        UiHostStartup.Configure(builder, new UiHostOptions(TimeSpan.FromMinutes(10)));
        builder.Services.AddSingleton(LaunchToken.FromValue(Token));
        var app = builder.Build();
        app.MapElectronHost();
        await app.StartAsync();
        return app;
    }

    private static async Task<WebSocket> ConnectAsync(WebApplication app)
    {
        var socket = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ui"), CancellationToken.None);
        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":1,"method":"session.hello","params":{"token":"{{{Token}}}","protocolVersion":1,"client":"electron-bridge","clientVersion":"1.0.0","capabilities":["state"]}}""");
        var hello = await ReceiveAsync(socket, frame => (int?)frame["id"] == 1);
        Assert.That(hello["result"], Is.Not.Null, hello.ToJsonString());
        return socket;
    }

    private static Task SendAsync(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The first frame <paramref name="match"/> accepts, skipping the others (e.g. a hello's own snapshots).</summary>
    private static async Task<JsonObject> ReceiveAsync(WebSocket socket, Func<JsonObject, bool> match)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(buffer, timeout.Token);
                message.Write(buffer, 0, received.Count);
            }
            while (!received.EndOfMessage);

            var frame = JsonNode.Parse(message.ToArray())!.AsObject();
            if (match(frame)) return frame;
        }
    }
}
