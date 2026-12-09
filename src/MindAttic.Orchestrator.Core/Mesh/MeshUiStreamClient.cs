using System.Net.WebSockets;
using System.Text;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The client side of the shared UI stream (docs/research/MESH_UI_SYNC.md 3.5 stage 2, M.ORCH-T3031): one WebSocket to each paired
/// peer's <c>GET /mesh/ui/stream</c> (M.ORCH-T3030), opened with this machine's peer key, which sends the replica's epoch and watermark
/// and then applies every batch the peer sends by the max-revision rule (<see cref="Take"/>), so a row another node writes shows here
/// without waiting for a poke or a tick. A link that drops or can't be opened calls the loss callback (the follower's catch-up through
/// the store, so the hints and the timed poll carry on as the fallback) and redials after <see cref="MeshUiReplica.Backoff"/>, from
/// <see cref="BackoffBaseMs"/> doubling to <see cref="BackoffMaxMs"/>, jittered so peers don't redial together; a link that brought a
/// batch starts again from the bottom. <see cref="Sync"/> keeps one link per peer that has a peer key, closing those to peers gone or
/// changed. Never throws to its caller; a failure is logged once until the link comes back.
/// </summary>
public sealed class MeshUiStreamClient : IDisposable
{
    /// <summary>The first redial's wait, before jitter.</summary>
    public const int BackoffBaseMs = 1000;

    /// <summary>The longest redial wait, before jitter.</summary>
    public const int BackoffMaxMs = 60000;

    /// <summary>The largest message read; a bigger one drops the link (and the store catch-up takes over).</summary>
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    /// <summary>How often the client pings, so a link that died silently is found.</summary>
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    /// <summary>What <see cref="Take"/> does with a batch: <see cref="Ignore"/> it (an older epoch, or a delta of an epoch this
    /// replica doesn't hold), <see cref="Replace"/> the rows with a snapshot of a newer epoch (or of any epoch before the replica
    /// caught up once), <see cref="Merge"/> it as a delta that joins the watermark (each row kept only when its revision is higher, the
    /// watermark moved to its end), or <see cref="Push"/> its rows one by one when it leaves a gap above the watermark (the watermark
    /// stays, and the store catch-up fills the gap).</summary>
    public enum Route { Ignore, Replace, Merge, Push }

    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshUiStream");
    private readonly MeshUiReplica replica;
    private readonly Func<MeshUiStreamBatch, Route> apply;
    private readonly Action lost;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Link> links = new(StringComparer.OrdinalIgnoreCase);
    private bool disposed;

    private sealed class Link(string identity)
    {
        public string Identity { get; } = identity;
        public CancellationTokenSource Stop { get; } = new();
        public volatile bool Connected;
    }

    /// <param name="replica">The replica whose epoch and watermark each link's hello names.</param>
    /// <param name="lost">Called when a link drops or can't be opened: the fallback catch-up through the store.</param>
    /// <param name="apply">Applies one batch (the follower's <see cref="MeshUiFollower.Streamed"/>, which also measures it); null:
    /// <see cref="Take"/> alone, calling <paramref name="lost"/> when it leaves a gap.</param>
    public MeshUiStreamClient(MeshUiReplica replica, Action lost, Func<MeshUiStreamBatch, Route>? apply = null)
    {
        this.replica = replica;
        this.lost = lost;
        this.apply = apply ?? (batch =>
        {
            var route = Take(replica, batch).Route;
            if (route is Route.Push or Route.Ignore) lost();
            return route;
        });
    }

    /// <summary>The peers a stream is opened to: every mesh peer remote with a valid name (GatewayRemotes.IsMeshPeer), and none when
    /// <c>mesh.transport</c> doesn't reach the peers over Tailscale (M.ORCH-T4472): under <c>mindattic</c> the Gateway carries the
    /// rows over the links' ui-sync channel into the kept row, and its Absorbed hint has the follower read them there.</summary>
    public static IReadOnlyList<GatewayRemote> Peers(OrchestratorSettings settings) =>
        !OverTailscale(settings) ? [] :
        [.. settings.Gateway.Remotes.Where(r => GatewayRemotes.IsMeshPeer(r) && GatewayRemotes.IsValidName(r.Name))
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())];

    /// <summary>Whether <c>mesh.transport</c> reaches the peers over Tailscale, where their UI streams are.</summary>
    public static bool OverTailscale(OrchestratorSettings settings) =>
        MeshTransportChoice.Kinds(settings.Gateway.MeshTransport).Contains(MeshOverlayKind.Tailscale);

    /// <summary>How many links are open now.</summary>
    public int Connected
    {
        get { lock (gate) return links.Values.Count(l => l.Connected); }
    }

    /// <summary>The peers a link is kept to now, open or redialling.</summary>
    public IReadOnlyList<string> Linked
    {
        get { lock (gate) return [.. links.Keys]; }
    }

    /// <summary>Keeps one link to each of <paramref name="peers"/>: starts those missing, closes those to a peer no longer named or
    /// whose URL, pin or key changed (started again with the new one). <paramref name="settings"/> is read again for a fresh peer key.</summary>
    public void Sync(IReadOnlyList<GatewayRemote> peers, Func<OrchestratorSettings> settings)
    {
        lock (gate)
        {
            if (disposed) return;
            var wanted = peers.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, link) in links.ToList())
                if (!wanted.TryGetValue(name, out var peer) || Identity(peer) != link.Identity)
                {
                    link.Stop.Cancel();
                    links.Remove(name);
                }
            foreach (var (name, peer) in wanted)
            {
                if (links.ContainsKey(name)) continue;
                var link = new Link(Identity(peer));
                links[name] = link;
                _ = Task.Run(() => RunAsync(peer, link, settings));
            }
        }
    }

    private static string Identity(GatewayRemote peer) =>
        string.Join('\n', GatewayRemotes.NormalizeUrl(peer.Url) ?? peer.Url, GatewayRemotes.NormalizePin(peer.CertSha256) ?? "", peer.SealedPeerKey ?? "", peer.Link ?? "");

    /// <summary>The route for <paramref name="batch"/> into a replica at <paramref name="epoch"/> and <paramref name="watermark"/>.</summary>
    public static Route RouteOf(MeshUiStreamBatch batch, long epoch, long watermark)
    {
        if (watermark <= 0 || batch.Epoch > epoch) return batch.IsSnapshot ? Route.Replace : Route.Ignore;
        if (batch.Epoch < epoch) return Route.Ignore;
        return batch.From <= watermark ? Route.Merge : Route.Push;
    }

    /// <summary>Applies <paramref name="batch"/> to <paramref name="replica"/> by <see cref="RouteOf"/>, only the replica's scope's rows.
    /// A same-epoch snapshot merges like a delta (a peer's mirror may be behind this replica, and a snapshot from it must not take rows
    /// back to older revisions). Answers the route taken and the keys whose rows changed. (An epoch change that the store catch-up
    /// applies between the route and the apply makes a merge replace the rows with the delta's; the next catch-up's snapshot repairs it.)</summary>
    public static (Route Route, IReadOnlyList<MeshUiReplica.Change> Changes) Take(MeshUiReplica replica, MeshUiStreamBatch batch)
    {
        var rows = batch.Rows.Where(r => r.Scope == replica.Scope).Select(ToRow).ToList();
        var watermark = replica.Watermark;
        var route = RouteOf(batch, replica.Epoch, watermark);
        IReadOnlyList<MeshUiReplica.Change> changes = route switch
        {
            Route.Replace => replica.Apply(new MeshUiState.Batch(batch.Epoch, 0, batch.To, rows)),
            // From is the replica's own watermark (above 0 here), so the replica merges rather than replacing.
            Route.Merge => replica.Apply(new MeshUiState.Batch(batch.Epoch, watermark, Math.Max(watermark, batch.To), rows)),
            Route.Push => [.. rows.SelectMany(r => replica.Apply(r))],
            _ => [],
        };
        return (route, changes);
    }

    /// <summary>A wire row as the store's.</summary>
    public static MeshUiState.Row ToRow(MeshUiWireRow r) =>
        new(r.Scope, r.Key, r.Deleted ? null : r.Value, r.Deleted, r.Rev, r.OpId, r.SetBy, r.SetByUser, r.SetAt);

    private async Task RunAsync(GatewayRemote peer, Link link, Func<OrchestratorSettings> settings)
    {
        var ct = link.Stop.Token;
        var attempts = 0;
        string? lastProblem = null;
        while (!ct.IsCancellationRequested)
        {
            var brought = false;
            string problem;
            try
            {
                using var client = new GatewayClient(peer, () => GatewayRemotes.Find(settings().Gateway, peer.Name));
                using var socket = await client.OpenUiStreamAsync(KeepAlive, ct).ConfigureAwait(false);
                link.Connected = true;
                if (lastProblem is not null) log.Information("Streaming the shared UI state from {Peer:l} again", peer.Name);
                lastProblem = null;
                var hello = MeshUiStreamWire.Write(new MeshUiStreamHello { Epoch = replica.Epoch, Watermark = replica.Watermark });
                await socket.SendAsync(Encoding.UTF8.GetBytes(hello), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
                while (await ReceiveAsync(socket, ct).ConfigureAwait(false) is { } text)
                {
                    if (MeshUiStreamWire.ParseBatch(text) is not { } batch) continue;
                    apply(batch);
                    brought = true;
                }
                problem = socket.CloseStatus is { } status ? $"closed ({(int)status} {socket.CloseStatusDescription})" : "closed";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
            finally { link.Connected = false; }
            if (ct.IsCancellationRequested) break;
            if (problem != lastProblem)
                log.Information("The shared UI stream from {Peer:l} is down ({Why:l}); catching up through the store and redialling", peer.Name, problem);
            lastProblem = problem;
            try { lost(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { log.Information("Catching up after the UI stream from {Peer:l} dropped: {Message:l}", peer.Name, ex.Message); }
            attempts = brought ? 1 : attempts + 1;
            try { await Task.Delay(MeshUiReplica.Backoff(attempts, BackoffBaseMs, BackoffMaxMs, Random.Shared.NextDouble()), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One whole text message; empty for a binary one (skipped); null once the peer closes. Throws past
    /// <see cref="MaxMessageBytes"/>.</summary>
    private static async Task<string?> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, result.Count);
            if (message.Length > MaxMessageBytes) throw new InvalidDataException($"a message over {MaxMessageBytes} bytes");
            if (!result.EndOfMessage) continue;
            return result.MessageType == WebSocketMessageType.Text ? Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length) : "";
        }
    }

    /// <summary>Closes every link.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var link in links.Values) link.Stop.Cancel();
            links.Clear();
        }
    }
}
