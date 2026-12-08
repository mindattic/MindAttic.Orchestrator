using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.UiHost;
using MindAttic.Orchestrator.UiHost.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's <c>/term</c> (M.ORCH-T3692) against a fake TermHost session on a test pipe: the attach sends an owner's Hello with
/// the page's size and replays the screen, input bytes reach the host and its output comes back, a page's resize reaches the
/// host as a Resize frame, the host's exit arrives as <c>{type:"exit"}</c> before the close, and a wrong token is refused.
/// </summary>
public sealed class UiHostTermSocketTests
{
    private const string Token = "FIXTURE_TOKEN_not_a_secret_0123456789abcdef";

    private readonly TempDirs temps = new();

    [Test]
    public async Task Attach_replays_input_echoes_and_resize_is_forwarded()
    {
        var pipe = "mindattic-test-term-" + Guid.NewGuid().ToString("N");
        await using var host = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var waiting = host.WaitForConnectionAsync();
        await using var app = await StartAsync(pipe);
        using var socket = await AttachAsync(app, Token, cols: 100, rows: 40);
        await waiting;

        var (kind, payload) = await TermProtocol.ReadFrameAsync(host);
        var hello = TermProtocol.ReadViewerHello(payload);
        Assert.Multiple(() =>
        {
            Assert.That(kind, Is.EqualTo(TermFrameKind.Hello));
            Assert.That(hello, Is.Not.Null);
            Assert.That((hello!.Cols, hello.Rows), Is.EqualTo(((ushort)100, (ushort)40)));
            Assert.That(hello.Interactive && hello.Owner, Is.True);
        });

        await host.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.Version, 100, 40)));
        await host.WriteAsync(TermProtocol.Frame(TermFrameKind.Size, TermProtocol.Size(100, 40, owned: true)));
        await host.WriteAsync(TermProtocol.Frame(TermFrameKind.Replay,
            TermProtocol.Replay(100, 40, TermModes.BracketedPaste, "\u001bcSCREEN"u8, "\u001b[?2004h"u8)));
        await host.WriteAsync(TermProtocol.Frame(TermFrameKind.Live, []));

        var size = await ReceiveTextAsync(socket);
        var replaySize = await ReceiveTextAsync(socket);
        var screen = await ReceiveBinaryAsync(socket);
        var reassert = await ReceiveBinaryAsync(socket);
        Assert.Multiple(() =>
        {
            Assert.That(size.ToJsonString(), Is.EqualTo("""{"type":"resize","cols":100,"rows":40,"owned":true}"""));
            Assert.That(replaySize.ToJsonString(), Is.EqualTo("""{"type":"resize","cols":100,"rows":40}"""));
            Assert.That(screen, Is.EqualTo("\u001bcSCREEN"));
            Assert.That(reassert, Is.EqualTo("\u001b[?2004h"));
        });

        await socket.SendAsync("hi\r"u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);
        (kind, payload) = await TermProtocol.ReadFrameAsync(host);
        Assert.That((kind, Encoding.UTF8.GetString(payload)), Is.EqualTo((TermFrameKind.Input, "hi\r")));
        await host.WriteAsync(TermProtocol.Frame(TermFrameKind.Output, payload));
        Assert.That(await ReceiveBinaryAsync(socket), Is.EqualTo("hi\r"));

        await SendTextAsync(socket, """{"type":"resize","cols":132,"rows":50}""");
        (kind, payload) = await TermProtocol.ReadFrameAsync(host);
        Assert.Multiple(() =>
        {
            Assert.That(kind, Is.EqualTo(TermFrameKind.Resize));
            Assert.That(TermProtocol.ReadSize(payload), Is.EqualTo(((ushort)132, (ushort)50)));
        });

        await host.WriteAsync(TermProtocol.Frame(TermFrameKind.Exit, TermProtocol.Exit(3)));
        Assert.That((await ReceiveTextAsync(socket)).ToJsonString(), Is.EqualTo("""{"type":"exit","code":3}"""));
        host.Disconnect();
        var buffer = new byte[1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var closed = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(closed.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That(socket.CloseStatus, Is.EqualTo(WebSocketCloseStatus.NormalClosure));
        });

        await app.StopAsync();
    }

    [Test]
    public async Task A_wrong_token_is_refused_before_any_session_is_reached()
    {
        var reached = false;
        await using var app = await StartAsync(null, (_, _) =>
        {
            reached = true;
            return Task.FromResult<Stream>(new MemoryStream());
        });
        using var socket = await AttachAsync(app, "not the token", cols: 80, rows: 24);

        var buffer = new byte[1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var closed = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(closed.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That((int?)socket.CloseStatus, Is.EqualTo(HostCloseCodes.Unauthorized));
            Assert.That(reached, Is.False);
        });

        await app.StopAsync();
    }

    [Test]
    public async Task A_session_nobody_serves_closes_with_no_such_session()
    {
        await using var app = await StartAsync("mindattic-test-term-" + Guid.NewGuid().ToString("N"));
        using var socket = await AttachAsync(app, Token, cols: 80, rows: 24);

        var buffer = new byte[1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var closed = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.That((int?)socket.CloseStatus, Is.EqualTo(TermSocket.NoSessionCode), closed.MessageType.ToString());

        await app.StopAsync();
    }

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private Task<WebApplication> StartAsync(string? pipe) =>
        StartAsync(pipe, (_, ct) => TermSendKeys.ConnectPipeAsync(pipe!, ct));

    private async Task<WebApplication> StartAsync(string? pipe, TermConnect connect)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        UiHostStartup.Configure(builder, new UiHostOptions(TimeSpan.FromMinutes(10)));
        builder.Services.AddSingleton(LaunchToken.FromValue(Token));
        builder.Services.AddSingleton(connect);
        var dir = temps.New();
        builder.Services.AddSingleton(new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir }));
        var app = builder.Build();
        app.MapElectronHost();
        app.MapTermSocket();
        await app.StartAsync();
        return app;
    }

    private static async Task<WebSocket> AttachAsync(WebApplication app, string token, int cols, int rows)
    {
        var socket = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost" + TermSocket.Path), CancellationToken.None);
        await SendTextAsync(socket, new JsonObject { ["token"] = token, ["sessionId"] = "fake-session", ["cols"] = cols, ["rows"] = rows }.ToJsonString());
        return socket;
    }

    private static Task SendTextAsync(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonObject> ReceiveTextAsync(WebSocket socket)
    {
        var (type, bytes) = await ReceiveAsync(socket);
        Assert.That(type, Is.EqualTo(WebSocketMessageType.Text));
        return JsonNode.Parse(bytes)!.AsObject();
    }

    private static async Task<string> ReceiveBinaryAsync(WebSocket socket)
    {
        var (type, bytes) = await ReceiveAsync(socket);
        Assert.That(type, Is.EqualTo(WebSocketMessageType.Binary));
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<(WebSocketMessageType Type, byte[] Bytes)> ReceiveAsync(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult received;
        do
        {
            received = await socket.ReceiveAsync(buffer, timeout.Token);
            message.Write(buffer, 0, received.Count);
        }
        while (!received.EndOfMessage);
        return (received.MessageType, message.ToArray());
    }
}
