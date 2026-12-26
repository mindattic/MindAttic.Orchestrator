using System.Net.WebSockets;
using System.Text;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The shared UI state as this gateway last read it (M.ORCH-T3030): every row by scope and key, the restore epoch and the highest
/// revision, fed batch by batch with <see cref="Take"/> (a snapshot first) and read by each <c>GET /mesh/ui/stream</c> subscriber with
/// <see cref="CatchUp"/>, so a connect, a reconnect and a live row all answer from memory by the store's own rule
/// (<c>MeshUiState.Since</c>): the rows above the client's watermark while its epoch is current and the watermark known, otherwise a
/// whole snapshot.
/// </summary>
internal sealed class MeshUiMirror
{
    private readonly object gate = new();
    private readonly Dictionary<(string Scope, string Key), MeshUiWireRow> rows = [];
    private long epoch, top;
    private bool ready;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes at the next <see cref="Take"/> that changed anything.</summary>
    public Task Changed { get { lock (gate) return changed.Task; } }

    /// <summary>Whether a snapshot came in yet (M.ORCH-T3044); until one does, <c>GET /mesh/ui/stream</c> answers 503.</summary>
    public bool Ready { get { lock (gate) return ready; } }

    /// <summary>Merges <paramref name="batch"/>: a snapshot replaces everything; any other batch is merged, a key's row kept only when
    /// its revision is higher, and is ignored before the first snapshot or when it names another epoch than the one held.</summary>
    public void Take(MeshUiStreamBatch batch)
    {
        TaskCompletionSource fire;
        lock (gate)
        {
            if (batch.IsSnapshot) { rows.Clear(); (epoch, top, ready) = (batch.Epoch, 0, true); }
            else if (!ready || batch.Epoch != epoch) return;
            foreach (var row in batch.Rows)
            {
                if (!rows.TryGetValue((row.Scope, row.Key), out var have) || row.Rev > have.Rev) rows[(row.Scope, row.Key)] = row;
                top = Math.Max(top, row.Rev);
            }
            (fire, changed) = (changed, new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        fire.TrySetResult();
    }

    /// <summary>What a client holding <paramref name="clientEpoch"/> up to <paramref name="watermark"/> is missing, in revision order;
    /// null before the first snapshot.</summary>
    public MeshUiStreamBatch? CatchUp(long clientEpoch, long watermark)
    {
        lock (gate)
        {
            if (!ready) return null;
            var from = clientEpoch == epoch && watermark > 0 && watermark <= top ? watermark : 0;
            var list = rows.Values.Where(r => r.Rev > from).OrderBy(r => r.Rev).ToList();
            return new() { Epoch = epoch, From = from, To = list.Count > 0 ? list[^1].Rev : from, Rows = list };
        }
    }
}

/// <summary>
/// One subscriber of <c>GET /mesh/ui/stream</c> (docs/research/MESH_UI_SYNC.md 3.5 stage 2, M.ORCH-T3030), once authenticated and
/// upgraded: reads its <see cref="MeshUiStreamHello"/>, sends the catch-up from it, then a batch each time the mirror moves past what
/// it last sent (a snapshot when the epoch changed). Access is checked again on every change and every <c>recheck</c>, so a revoked
/// peer key or an expired token closes it with 1008; the client redials with a fresh token. WebSocket Ping/Pong (set on the accept)
/// finds a dead peer. A hello asking for topics also gets this machine's (<see cref="PeerTopics.FollowAsync"/>, M.ORCH-T5753), and
/// topics the client sends go to <c>took</c>, so changes go both ways on a stream only the client can open.
/// </summary>
internal static class GatewayUiStream
{
    public static async Task ServeAsync(WebSocket socket, MeshUiMirror mirror, Func<string?> refused, TimeSpan recheck, CancellationToken ct,
        PeerTopics? topics = null, Action<IReadOnlyList<ChangeNotice?>>? took = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var following = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using var sending = new SemaphoreSlim(1, 1);
        var topicsSent = Task.CompletedTask;
        async Task SendAsync(string text)
        {
            await sending.WaitAsync(stop.Token).ConfigureAwait(false);
            try { await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, stop.Token).ConfigureAwait(false); }
            finally { sending.Release(); }
        }
        // A close is a send too, so the topics stop first.
        async Task EndAsync(WebSocketCloseStatus status, string why)
        {
            await following.CancelAsync().ConfigureAwait(false);
            await topicsSent.ConfigureAwait(false);
            await CloseAsync(socket, status, why).ConfigureAwait(false);
        }
        try
        {
            var hello = MeshUiStreamWire.ParseHello(await ReceiveTextAsync(socket, MeshUiStreamWire.MaxHelloBytes, stop.Token).ConfigureAwait(false));
            if (hello is null) { await CloseAsync(socket, WebSocketCloseStatus.InvalidPayloadData, "bad hello").ConfigureAwait(false); return; }
            var reading = DrainAsync(socket, notices => { if (refused() is null) took?.Invoke(notices); }, stop.Token);
            if (topics is not null && hello.Topics)
                topicsSent = topics.FollowAsync(notices => refused() is null ? SendAsync(PeerTopics.Write(notices)) : Task.CompletedTask, following.Token);
            var (epoch, watermark, first) = (hello.Epoch, hello.Watermark, true);
            while (!stop.IsCancellationRequested)
            {
                var next = mirror.Changed;
                if (refused() is { } why) { await EndAsync(WebSocketCloseStatus.PolicyViolation, why).ConfigureAwait(false); return; }
                if (mirror.CatchUp(epoch, watermark) is { } batch && (first || batch.Rows.Count > 0 || batch.Epoch != epoch))
                {
                    await SendAsync(MeshUiStreamWire.Write(batch)).ConfigureAwait(false);
                    (epoch, watermark, first) = (batch.Epoch, batch.To, false);
                }
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var done = await Task.WhenAny(next, reading, Task.Delay(recheck, wait.Token)).ConfigureAwait(false);
                await wait.CancelAsync().ConfigureAwait(false);
                if (done == reading) break;
            }
            await EndAsync(WebSocketCloseStatus.NormalClosure, "done").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try { await topicsSent.ConfigureAwait(false); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        }
    }

    /// <summary>One whole text message of at most <paramref name="max"/> bytes; null for anything else.</summary>
    private static async Task<string?> ReceiveTextAsync(WebSocket socket, int max, CancellationToken ct)
    {
        var buffer = new byte[max];
        var count = 0;
        while (count < max)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
            if (result.MessageType != WebSocketMessageType.Text) return null;
            count += result.Count;
            if (result.EndOfMessage) return Encoding.UTF8.GetString(buffer, 0, count);
        }
        return null;
    }

    /// <summary>Reads what the client sends after its hello, ending when it closes or the socket fails: topics messages go to
    /// <paramref name="took"/>, anything else and one over <see cref="PeerTopics.MaxMessageBytes"/> is dropped.</summary>
    private static async Task DrainAsync(WebSocket socket, Action<IReadOnlyList<ChangeNotice?>> took, CancellationToken ct)
    {
        var buffer = new byte[PeerTopics.MaxMessageBytes];
        var (count, tooLong) = (0, false);
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                count += result.Count;
                if (!result.EndOfMessage)
                {
                    if (count == buffer.Length) (count, tooLong) = (0, true);
                    continue;
                }
                if (!tooLong && result.MessageType == WebSocketMessageType.Text && PeerTopics.Parse(Encoding.UTF8.GetString(buffer, 0, count)) is { } notices)
                    took(notices);
                (count, tooLong) = (0, false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
    }

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string why)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await socket.CloseOutputAsync(status, why, limit.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
    }
}
