using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// The UI stream's feed (M.ORCH-T3044): <c>orchestrator ui follow</c>'s lines (a snapshot first, then only news), the gateway taking
/// them into its mirror, a poke's hint reaching the running command, the command started again after it exits, and the poll setting.
/// </summary>
public sealed partial class GatewayTests
{
    private static MeshUiState.Row StoreRow(string key, long rev) =>
        new("owner", key, "1", false, rev, Guid.NewGuid(), "omni", null, new DateTime(2026, 12, 5, 6, 0, 0, DateTimeKind.Utc));

    [Test]
    public void Ui_follow_prints_a_snapshot_first_then_only_reads_that_found_rows_or_another_epoch()
    {
        var cursor = new UiFollowCursor();
        Assert.That((cursor.Epoch, cursor.Watermark), Is.EqualTo((-1L, 0L)), "the first read is a snapshot");

        var empty = cursor.Take(new MeshUiState.Batch(2, 0, 0, []));
        Assert.That(MeshUiStreamWire.ParseBatch(empty)!.IsSnapshot, Is.True, "an empty store still sends its snapshot");
        Assert.That(cursor.Take(new MeshUiState.Batch(2, 0, 0, [])), Is.Null, "nothing new");

        var rows = MeshUiStreamWire.ParseBatch(cursor.Take(new MeshUiState.Batch(2, 0, 5, [StoreRow("a", 4), StoreRow("b", 5)])))!;
        Assert.That(rows.Rows.Select(r => (r.Key, r.Rev)), Is.EqualTo(new[] { ("a", 4L), ("b", 5L) }));
        Assert.That((cursor.Epoch, cursor.Watermark), Is.EqualTo((2L, 5L)));
        Assert.That(cursor.Take(new MeshUiState.Batch(2, 5, 5, [])), Is.Null);

        var restored = MeshUiStreamWire.ParseBatch(cursor.Take(new MeshUiState.Batch(3, 0, 0, [])))!;
        Assert.That((restored.Epoch, restored.IsSnapshot), Is.EqualTo((3L, true)), "another epoch is always sent");
        Assert.That((cursor.Epoch, cursor.Watermark), Is.EqualTo((3L, 0L)));
    }

    [Test]
    public void The_ui_feed_takes_follow_lines_into_the_mirror_and_skips_anything_else()
    {
        var mirror = new MeshUiMirror();
        var feed = new MeshUiFeed(mirror, (_, _) => Task.FromResult(0), _ => { });
        Assert.That(feed.Line("Couldn't read the shared UI state"), Is.False);
        Assert.That(feed.Line("{not json"), Is.False);
        Assert.That(feed.Line(""), Is.False);
        Assert.That(feed.Line(null), Is.False);
        Assert.That(feed.Line("{\"epoch\":1,\"from\":4,\"to\":2,\"rows\":[]}"), Is.False, "to below from");
        Assert.That(mirror.Ready, Is.False);

        var cursor = new UiFollowCursor();
        Assert.That(feed.Line(cursor.Take(new MeshUiState.Batch(1, 0, 2, [StoreRow("a", 1), StoreRow("b", 2)]))), Is.True);
        Assert.That(feed.Line(cursor.Take(new MeshUiState.Batch(1, 2, 3, [StoreRow("a", 3)]))), Is.True);
        Assert.That(mirror.Ready, Is.True);
        var all = mirror.CatchUp(1, 0)!;
        Assert.That(all.Rows.Select(r => (r.Key, r.Rev)), Is.EqualTo(new[] { ("b", 2L), ("a", 3L) }));
        Assert.That(mirror.CatchUp(1, 2)!.Rows.Select(r => r.Rev), Is.EqualTo(new[] { 3L }));
    }

    [Test]
    public async Task The_ui_feed_starts_follow_again_after_it_exits_and_passes_hints_to_the_running_one()
    {
        var mirror = new MeshUiMirror();
        var logged = new List<string>();
        var hints = new StringWriter();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var feed = new MeshUiFeed(mirror, (f, ct) =>
        {
            if (f.Starts == 1)
            {
                f.Attach(hints);
                f.Hint();
                f.Line(MeshUiStreamWire.Write(UiBatch(1, 0, UiRow("a", 1))));
            }
            if (f.Starts >= 4) stop.Cancel();
            return Task.FromResult(f.Starts);
        }, line => { lock (logged) logged.Add(line); }, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(4));

        await feed.RunAsync(stop.Token);

        Assert.That(feed.Starts, Is.EqualTo(4));
        Assert.That(hints.ToString(), Is.EqualTo(Environment.NewLine), "one hint, one line on its standard input");
        feed.Hint();
        Assert.That(hints.ToString(), Is.EqualTo(Environment.NewLine), "no hint once it ended");
        Assert.That(mirror.Ready, Is.True);
        Assert.That(logged, Has.Some.Contains("exited with 1"));
        Assert.That(logged, Has.Some.Contains("exited with 3"));
    }

    [Test]
    public async Task The_ui_feed_keeps_going_after_a_run_throws()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var feed = new MeshUiFeed(new MeshUiMirror(), (f, _) =>
        {
            if (f.Starts >= 2) stop.Cancel();
            return f.Starts == 1 ? throw new InvalidOperationException("didn't start") : Task.FromResult(0);
        }, _ => { }, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2));
        await feed.RunAsync(stop.Token);
        Assert.That(feed.Starts, Is.EqualTo(2));
    }

    [Test]
    public async Task The_ui_stream_answers_503_until_the_feed_brings_its_first_snapshot_then_serves()
    {
        var mirror = new MeshUiMirror();
        await using var gateway = await TestGateway.StartAsync(peerKeys: new LivePeer(Omni), meshUi: mirror);
        var client = gateway.Server.CreateWebSocketClient();
        var token = gateway.Services.Tokens.Issue(Owner, GatewayScopes.Peer, TimeSpan.FromMinutes(5), Omni).Token;
        client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + token;
        var refused = Assert.CatchAsync<Exception>(async () => await client.ConnectAsync(new Uri("ws://localhost" + MeshUiStreamWire.Path), Timeout()));
        Assert.That(refused!.Message, Does.Contain("503"));

        var feed = new MeshUiFeed(mirror, (_, _) => Task.FromResult(0), _ => { });
        Assert.That(feed.Line(new UiFollowCursor().Take(new MeshUiState.Batch(1, 0, 1, [StoreRow("a", 1)]))), Is.True);
        using var socket = await client.ConnectAsync(new Uri("ws://localhost" + MeshUiStreamWire.Path), Timeout());
        await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(MeshUiStreamWire.Write(new MeshUiStreamHello())),
            System.Net.WebSockets.WebSocketMessageType.Text, true, Timeout());
        var snapshot = await ReceiveUiBatch(socket);
        Assert.That((snapshot.IsSnapshot, snapshot.Rows.Single().Key), Is.EqualTo((true, "a")));
        await socket.CloseOutputAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "done", Timeout());
    }

    [Test]
    public void The_ui_follow_poll_is_a_gateway_setting_passed_as_an_option()
    {
        Assert.That(MeshUiFeed.FollowArguments(250), Is.EqualTo(new[] { "ui", "follow", "--poll-ms", "250" }));
        Assert.That(new GatewaySettings().Arguments(), Does.Not.Contain("--ui-follow-poll-ms"));
        var args = new GatewaySettings { UiFollowPollMs = 250 }.Arguments();
        Assert.That(args.SkipWhile(a => a != "--ui-follow-poll-ms").Skip(1).First(), Is.EqualTo("250"));
        Assert.That(new GatewaySettings { UiFollowPollMs = 5 }.Arguments().SkipWhile(a => a != "--ui-follow-poll-ms").Skip(1).First(),
            Is.EqualTo(GatewaySettings.MinUiFollowPollMs.ToString()));
        Assert.That(GatewayOptions.Parse(["--ui-follow-poll-ms", "250"], out _)!.UiFollowPollMs, Is.EqualTo(250));
        Assert.That(GatewayOptions.Parse(["--ui-follow-poll-ms", "50"], out _), Is.Null);
        Assert.That(GatewayOptions.Parse([], out _)!.UiFollowPollMs, Is.EqualTo(GatewayOptions.DefaultUiFollowPollMs));
        var vault = OrchestratorGatewayVaultSettings.From(new GatewaySettings { UiFollowPollMs = 750 });
        Assert.That(vault.UiFollowPollMs, Is.EqualTo(750));
    }
}
