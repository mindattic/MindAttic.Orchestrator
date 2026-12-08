using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;
using CoreTabs = MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using TabEntry = MindAttic.Orchestrator.Ui.Contract.TabEntry;
using TabKind = MindAttic.Orchestrator.Ui.Contract.TabKind;
using TabState = MindAttic.Orchestrator.Ui.Contract.TabState;
using TabsSlice = MindAttic.Orchestrator.Ui.Contract.TabsSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core slices on the kit state store (M.ORCH-T3646): a burst of changes to a <see cref="IUiSliceSource"/> reaches a subscriber
/// over <c>/ui</c> as one state.patch, the tabs slice reads back as the contract's generated <see cref="TabsSlice"/>, and
/// <c>host.info</c> still publishes beside it.
/// </summary>
public sealed class SliceAdapterTests
{
    private const string Token = "FIXTURE_TOKEN_not_a_secret_0123456789abcdef";
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task A_burst_of_tab_changes_reaches_a_subscriber_as_one_patch()
    {
        await using var app = await StartAsync();
        var state = app.Services.GetRequiredService<IElectronState>();
        var tabs = app.Services.GetRequiredService<DashboardModel>().Tabs;
        using var socket = await ConnectAsync(app);

        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"paths":["{{{OrchestratorStatePaths.Tabs}}}","{{{OrchestratorStatePaths.HostInfo}}}"]}}""");
        await ReceiveAsync(socket, frame => IsFor(frame, "state.snapshot", OrchestratorStatePaths.Tabs));
        await ReceiveAsync(socket, frame => IsFor(frame, "state.snapshot", OrchestratorStatePaths.HostInfo));
        var before = state.Seq(OrchestratorStatePaths.Tabs);

        tabs.Put("a@example.com", Tab("t1", "One"));
        tabs.Put("a@example.com", Tab("t2", "Two"));
        tabs.Put("b@example.com", Tab("t3", "Three") with { Color = "#112233" });

        var patch = await ReceiveAsync(socket, frame => IsFor(frame, "state.patch", OrchestratorStatePaths.Tabs));
        await Task.Delay(300);
        var slice = state.Get<TabsSlice>(OrchestratorStatePaths.Tabs);

        Assert.Multiple(() =>
        {
            Assert.That((long?)patch["params"]!["seq"], Is.EqualTo(before + 1), patch.ToJsonString());
            Assert.That(state.Seq(OrchestratorStatePaths.Tabs), Is.EqualTo(before + 1));
            Assert.That(slice!.Logins.Select(l => l.Login), Is.EqualTo(new[] { "a@example.com", "b@example.com" }));
            Assert.That(slice.Logins[0].Tabs.Select(t => t.Id), Is.EqualTo(new[] { "t1", "t2" }));
            Assert.That(slice.Logins[1].Tabs[0], Is.EqualTo(new TabEntry("t3", TabKind.Terminal, "Three", TabState.Busy, "#112233",
                slice.Logins[1].Tabs[0].Order, null, null, null)));
            Assert.That(slice.PendingMoves, Is.Empty);
        });

        await app.StopAsync();
    }

    [Test]
    public async Task Changes_are_gathered_for_the_setting_then_published_once()
    {
        var state = new StateStore();
        var source = new FakeSource();
        var adapter = new SliceAdapter(state, [source], new UiHostOptions(TimeSpan.FromMinutes(10), 100), NullLogger<SliceAdapter>.Instance);
        await adapter.StartAsync(CancellationToken.None);
        var started = state.Seq(FakeSource.Path);

        for (var i = 1; i <= 5; i++) source.Set(i);
        var during = state.Seq(FakeSource.Path);
        await Task.Delay(400);

        Assert.Multiple(() =>
        {
            Assert.That(started, Is.EqualTo(1));
            Assert.That(during, Is.EqualTo(1));
            Assert.That(state.Seq(FakeSource.Path), Is.EqualTo(2));
            Assert.That(state.Get<int>(FakeSource.Path), Is.EqualTo(5));
        });

        await adapter.StopAsync(CancellationToken.None);
        source.Set(6);
        await Task.Delay(300);
        Assert.That(state.Seq(FakeSource.Path), Is.EqualTo(2));
    }

    [Test]
    public void The_coalescing_comes_from_its_setting_within_range()
    {
        Assert.Multiple(() =>
        {
            Assert.That(UiHostOptions.From(new OrchestratorSettings()).SliceCoalesceMs, Is.EqualTo(33));
            Assert.That(UiHostOptions.From(new OrchestratorSettings { UiHostSliceCoalesceMs = 50 }).SliceCoalesceMs, Is.EqualTo(50));
            Assert.That(UiHostOptions.From(new OrchestratorSettings { UiHostSliceCoalesceMs = 5000 }).SliceCoalesceMs, Is.EqualTo(1000));
        });
    }

    private sealed class FakeSource : IUiSliceSource
    {
        public const string Path = "test.slice";
        private int value;

        public string StatePath => Path;

        public object Slice() => Volatile.Read(ref value);

        public event Action? Changed;

        public void Set(int next)
        {
            Volatile.Write(ref value, next);
            Changed?.Invoke();
        }
    }

    private static CoreTabs.TabEntry Tab(string id, string title) =>
        new(id, CoreTabs.TabKind.Terminal, title, CoreTabs.TabState.Busy, null, "");

    private static bool IsFor(JsonObject frame, string method, string path) =>
        (string?)frame["method"] == method && (string?)frame["params"]?["path"] == path;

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
        await app.StartAsync();
        return app;
    }

    private static async Task<WebSocket> ConnectAsync(WebApplication app)
    {
        var socket = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ui"), CancellationToken.None);
        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":1,"method":"session.hello","params":{"token":"{{{Token}}}","protocolVersion":1,"client":"electron-bridge","clientVersion":"1.0.0","capabilities":["state","state.patch"]}}""");
        var hello = await ReceiveAsync(socket, frame => (int?)frame["id"] == 1);
        Assert.That(hello["result"], Is.Not.Null, hello.ToJsonString());
        return socket;
    }

    private static Task SendAsync(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The first frame <paramref name="match"/> accepts, skipping the others.</summary>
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
            if (JsonNode.Parse(message.ToArray()) is JsonObject frame && match(frame)) return frame;
        }
    }
}
