using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// <c>GET /mesh/ui/stream</c> (M.ORCH-T3030): the wire's JSON, a catch-up from the client's watermark followed by live rows, a
/// snapshot whenever the restore epoch changed, and only a live peer's token let in.
/// </summary>
public sealed partial class GatewayTests
{
    private static MeshUiWireRow UiRow(string key, long rev, string? value = "1") =>
        new() { Scope = "owner", Key = key, Value = value, Deleted = value is null, Rev = rev, OpId = Guid.NewGuid(), SetBy = "omni", SetAt = new DateTime(2026, 12, 5, 6, 0, 0, DateTimeKind.Utc) };

    private static MeshUiStreamBatch UiBatch(long epoch, long from, params MeshUiWireRow[] rows) =>
        new() { Epoch = epoch, From = from, To = rows.Length > 0 ? rows.Max(r => r.Rev) : from, Rows = rows };

    [Test]
    public void The_ui_stream_wire_is_json_with_the_batch_fields_and_the_row_fields_and_refuses_a_bad_hello()
    {
        var json = MeshUiStreamWire.Write(UiBatch(3, 7, UiRow("setting/Theme", 8, "\"dark\""), UiRow("tab/x/name", 9, null)));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("epoch").GetInt64(), Is.EqualTo(3));
        Assert.That(root.GetProperty("from").GetInt64(), Is.EqualTo(7));
        Assert.That(root.GetProperty("to").GetInt64(), Is.EqualTo(9));
        Assert.That(root.TryGetProperty("isSnapshot", out _), Is.False);
        var first = root.GetProperty("rows")[0];
        Assert.That(first.GetProperty("key").GetString(), Is.EqualTo("setting/Theme"));
        Assert.That(first.GetProperty("value").GetString(), Is.EqualTo("\"dark\""));
        foreach (var name in new[] { "scope", "deleted", "rev", "opId", "setBy", "setByUser", "setAt" })
            Assert.That(first.TryGetProperty(name, out _), Is.True, name);
        Assert.That(root.GetProperty("rows")[1].GetProperty("deleted").GetBoolean(), Is.True);

        var back = MeshUiStreamWire.ParseBatch(json)!;
        Assert.That(back.IsSnapshot, Is.False);
        Assert.That(back.Rows.Select(r => r.Rev), Is.EqualTo(new[] { 8L, 9L }));
        Assert.That(MeshUiStreamWire.ParseHello(MeshUiStreamWire.Write(new MeshUiStreamHello { Epoch = 2, Watermark = 40 })),
            Is.EqualTo(new MeshUiStreamHello { Epoch = 2, Watermark = 40 }));
        Assert.That(MeshUiStreamWire.ParseHello("{\"epoch\":0,\"watermark\":-1}"), Is.Null);
        Assert.That(MeshUiStreamWire.ParseHello("not json"), Is.Null);
    }

    [Test]
    public void The_ui_mirror_answers_from_a_known_watermark_and_a_snapshot_for_an_unknown_one_or_another_epoch()
    {
        var mirror = new MeshUiMirror();
        Assert.That(mirror.CatchUp(1, 0), Is.Null, "nothing before the first snapshot");
        mirror.Take(UiBatch(1, 5, UiRow("a", 6)));
        Assert.That(mirror.CatchUp(1, 0), Is.Null, "a batch before the first snapshot is ignored");
        mirror.Take(UiBatch(1, 0, UiRow("a", 1), UiRow("b", 2), UiRow("c", 3)));
        mirror.Take(UiBatch(1, 3, UiRow("a", 4)));
        mirror.Take(UiBatch(1, 3, UiRow("b", 2, "stale")));

        var resumed = mirror.CatchUp(1, 2)!;
        Assert.That((resumed.From, resumed.To), Is.EqualTo((2L, 4L)));
        Assert.That(resumed.Rows.Select(r => (r.Key, r.Rev)), Is.EqualTo(new[] { ("c", 3L), ("a", 4L) }));
        Assert.That(mirror.CatchUp(1, 4)!.Rows, Is.Empty);
        Assert.That(mirror.CatchUp(1, 9)!.IsSnapshot, Is.True, "a watermark above the store's top is a snapshot");
        var other = mirror.CatchUp(0, 4)!;
        Assert.That(other.IsSnapshot, Is.True, "another epoch is a snapshot");
        Assert.That(other.Rows.Select(r => r.Value), Is.EqualTo(new[] { "1", "1", "1" }), "the stale row never replaced the newer one");
    }

    [Test]
    public async Task The_ui_stream_resumes_from_the_watermark_then_streams_rows_and_a_snapshot_on_an_epoch_change()
    {
        var mirror = new MeshUiMirror();
        mirror.Take(UiBatch(1, 0, UiRow("a", 1), UiRow("b", 2), UiRow("c", 3)));
        await using var gateway = await TestGateway.StartAsync(peerKeys: new LivePeer(Omni), meshUi: mirror);
        var client = gateway.Server.CreateWebSocketClient();
        var token = gateway.Services.Tokens.Issue(Owner, GatewayScopes.Peer, TimeSpan.FromMinutes(5), Omni).Token;
        client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + token;
        using var socket = await client.ConnectAsync(new Uri("ws://localhost" + MeshUiStreamWire.Path), Timeout());
        await socket.SendAsync(Encoding.UTF8.GetBytes(MeshUiStreamWire.Write(new MeshUiStreamHello { Epoch = 1, Watermark = 2 })),
            WebSocketMessageType.Text, true, Timeout());

        var catchUp = await ReceiveUiBatch(socket);
        Assert.That((catchUp.Epoch, catchUp.From, catchUp.To), Is.EqualTo((1L, 2L, 3L)));
        Assert.That(catchUp.Rows.Select(r => r.Key), Is.EqualTo(new[] { "c" }));

        mirror.Take(UiBatch(1, 3, UiRow("d", 4)));
        var live = await ReceiveUiBatch(socket);
        Assert.That((live.From, live.To), Is.EqualTo((3L, 4L)));
        Assert.That(live.Rows.Select(r => r.Key), Is.EqualTo(new[] { "d" }));

        mirror.Take(UiBatch(2, 0, UiRow("a", 1, "restored")));
        var snapshot = await ReceiveUiBatch(socket);
        Assert.That(snapshot.IsSnapshot, Is.True);
        Assert.That(snapshot.Epoch, Is.EqualTo(2));
        Assert.That(snapshot.Rows.Select(r => r.Value), Is.EqualTo(new[] { "restored" }));
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", Timeout());
    }

    [Test]
    public async Task The_ui_stream_refuses_no_token_a_non_peer_token_and_a_revoked_peer()
    {
        var mirror = new MeshUiMirror();
        await using var gateway = await TestGateway.StartAsync(peerKeys: new LivePeer(Omni), meshUi: mirror);
        using var anonymous = gateway.Server.CreateClient();
        Assert.That((await anonymous.GetAsync(MeshUiStreamWire.Path)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        using var owner = gateway.Server.CreateClient();
        owner.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Interact));
        Assert.That((await owner.GetAsync(MeshUiStreamWire.Path)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        using var revoked = gateway.Server.CreateClient();
        revoked.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Services.Tokens.Issue(Owner, GatewayScopes.Peer, TimeSpan.FromMinutes(5), "laptop").Token);
        Assert.That((await revoked.GetAsync(MeshUiStreamWire.Path)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static async Task<MeshUiStreamBatch> ReceiveUiBatch(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, Timeout());
            Assert.That(result.MessageType, Is.EqualTo(WebSocketMessageType.Text));
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return MeshUiStreamWire.ParseBatch(Encoding.UTF8.GetString(message.ToArray()))!;
    }
}
