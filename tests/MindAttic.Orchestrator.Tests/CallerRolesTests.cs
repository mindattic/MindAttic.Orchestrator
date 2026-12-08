using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's caller roles (M.ORCH-T3801): <c>host.info</c> and <c>cmd.*</c> answer an Electron caller, and a ChatHost-only
/// method (a test one here until <c>chat.launchEnv</c>, M.ORCH-T3767, reaches the contract) answers 1006 Forbidden to every
/// role but <c>chathost</c>, read from the kit hello's <c>role</c> through <see cref="IHostCallContextAccessor"/>.
/// </summary>
public sealed class CallerRolesTests
{
    private const string Token = "FIXTURE_TOKEN_not_a_secret_0123456789abcdef";
    private const string ChatHostOnly = "test.chatHostOnly";

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task Host_info_and_commands_answer_an_electron_caller()
    {
        await using var app = await StartAsync();
        using var socket = await ConnectAsync(app, CallerRoles.Electron);

        await SendAsync(socket, """{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"paths":["host.info"]}}""");
        var snapshot = await ReceiveAsync(socket, frame => (string?)frame["method"] == "state.snapshot");
        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdTicketsOpen}}}","params":{"id":"m.orch-t3801"}}""");
        var command = await ReceiveAsync(socket, frame => (int?)frame["id"] == 3);

        Assert.Multiple(() =>
        {
            Assert.That((string?)snapshot["params"]!["path"], Is.EqualTo(OrchestratorStatePaths.HostInfo));
            Assert.That(snapshot["params"]!["value"], Is.Not.Null);
            Assert.That(command["result"], Is.Not.Null, command.ToJsonString());
        });

        await app.StopAsync();
    }

    [TestCase(CallerRoles.Electron)]
    [TestCase(CallerRoles.Test)]
    [TestCase(null)]
    public async Task A_chathost_only_method_refuses_any_other_caller(string? role)
    {
        await using var app = await StartAsync();
        using var socket = await ConnectAsync(app, role);

        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":2,"method":"{{{ChatHostOnly}}}","params":{}}""");
        var reply = await ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["error"]?["code"], Is.EqualTo(JsonRpcErrorCodes.Forbidden), reply.ToJsonString());
            Assert.That((string?)reply["error"]?["data"]?["role"], Is.EqualTo(role ?? ""));
            Assert.That(reply["result"], Is.Null);
        });

        await app.StopAsync();
    }

    [Test]
    public async Task A_chathost_only_method_answers_the_chathost()
    {
        await using var app = await StartAsync();
        using var socket = await ConnectAsync(app, CallerRoles.ChatHost);

        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":2,"method":"{{{ChatHostOnly}}}","params":{}}""");
        var reply = await ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        Assert.That((bool?)reply["result"], Is.True, reply.ToJsonString());

        await app.StopAsync();
    }

    private async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        UiHostStartup.Configure(builder, new UiHostOptions(TimeSpan.FromMinutes(10)));
        builder.Services.AddSingleton(LaunchToken.FromValue(Token));
        var dir = temps.New();
        builder.Services.AddSingleton(new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir }));
        var app = builder.Build();
        app.MapElectronHost();
        app.MapMethod(ChatHostOnly, (IHostCallContextAccessor calls) =>
        {
            CallerRoles.RequireChatHost(calls);
            return true;
        });
        await app.StartAsync();
        return app;
    }

    private static async Task<WebSocket> ConnectAsync(WebApplication app, string? role)
    {
        var socket = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ui"), CancellationToken.None);
        var roleField = role is null ? "" : $",\"role\":\"{role}\"";
        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":1,"method":"session.hello","params":{"token":"{{{Token}}}","protocolVersion":1,"client":"electron-bridge","clientVersion":"1.0.0","capabilities":["state"]{{{roleField}}}}}""");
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
