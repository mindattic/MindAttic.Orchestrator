using System.Collections.Concurrent;
using System.Text.Json;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>How the ui-sync channel batches and how often it looks for rows other processes on this machine kept (M.ORCH-T3704).</summary>
public sealed record UiSyncOptions(int BatchRows, TimeSpan SyncEvery)
{
    public const int MinBatchRows = 1, MaxBatchRows = 5000, MinSyncMs = 100, MaxSyncMs = 60000;

    public static UiSyncOptions From(OrchestratorSettings s) => new(
        Math.Clamp(s.MeshUiPeerBatchRows, MinBatchRows, MaxBatchRows),
        TimeSpan.FromMilliseconds(Math.Clamp(s.MeshUiPeerSyncMs, MinSyncMs, MaxSyncMs)));

    public static UiSyncOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>One key and the revision held for it, in a <c>digest</c>.</summary>
public sealed record UiSyncKey(string Key, long Rev);

/// <summary>One message of the ui-sync channel: a <c>digest</c> (part of the keys and revisions held; <see cref="Last"/> on its final
/// part, and <see cref="Ask"/> there when the sender wants the other's digest back) or <c>rows</c>, always for one scope and restore
/// epoch.</summary>
public sealed record UiSyncMessage(int V, string Type, string Scope, long Epoch, IReadOnlyList<UiSyncKey>? Digest = null,
    IReadOnlyList<MeshUiState.Row>? Rows = null, bool Last = false, bool Ask = false);

/// <summary>
/// Carries <see cref="MeshUiReplica"/>'s rows peer to peer on the <see cref="ChannelKinds.UiSync"/> channel (M.ORCH-T3704,
/// docs/electron/mesh-transport.md section 9), beside the shared database's path rather than instead of it. The node that dialled a
/// link opens the link's one ui-sync channel; on it each side sends a digest of every row it holds (key and revision), and answers
/// the other's with the rows it holds at a higher revision or that the other lacks, so both catch up on (re)connect. After that
/// each row the replica takes in from anywhere (the store's answer, a catch-up, another process's kept copy, another peer) is sent
/// to every other link as it changes. Only rows the store has numbered travel, never a pending edit, and they merge with
/// <see cref="MeshUiReplica.Apply(MeshUiState.Row)"/>: a key keeps the higher revision and an equal one leaves the row held, so
/// a row that arrives by both paths, or twice, changes nothing the second time. Rows and digests of another scope or restore
/// epoch are ignored, since revisions of different epochs don't compare; when the replica's epoch changes, a digest asking for the
/// other's back goes on every live channel, so two nodes that move to a new epoch one after the other still catch up (M.ORCH-T3802).
/// </summary>
public sealed class PeerReplicaSync : IDisposable
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [ThreadStatic] private static string? applyingFrom;

    private readonly MeshUiReplica replica;
    private readonly UiSyncOptions options;
    private readonly Action<string>? log;
    private readonly ConcurrentDictionary<PeerChannel, byte> live = new();
    private readonly CancellationTokenSource stop = new();
    private int maxMessage = ChannelOptions.Default.MaxMessage;
    private long announced;

    public PeerReplicaSync(MeshUiReplica replica, UiSyncOptions? options = null, Action<string>? log = null)
    {
        this.replica = replica;
        this.options = options ?? UiSyncOptions.Default;
        this.log = log;
        announced = replica.Epoch;
        replica.Changed += OnChanged;
    }

    /// <summary>Serves the ui-sync channel on <paramref name="channels"/>: each one a peer opens runs a session.</summary>
    public void Register(ChannelRegistry channels)
    {
        maxMessage = channels.Options.MaxMessage;
        channels.Register(ChannelKinds.UiSync, RunAsync);
    }

    /// <summary>Opens the ui-sync channel to <paramref name="link"/>'s peer through <paramref name="channels"/> and runs the session
    /// until either side ends it.</summary>
    public async Task OpenAsync(ChannelRegistry channels, IPeerLink link, CancellationToken cancel = default)
    {
        maxMessage = channels.Options.MaxMessage;
        await using var channel = await channels.OpenAsync(link, ChannelKinds.UiSync, cancel: cancel);
        await RunAsync(channel, cancel);
    }

    /// <summary>Syncs over every link <paramref name="manager"/> holds: the channel is served on its registry, a link this node dialled
    /// opens one as it comes up (and every such link already up opens one now), and the replica's kept copy is re-read every
    /// <see cref="UiSyncOptions.SyncEvery"/> so rows the dashboard, daemon or CLI took in reach the peers.</summary>
    public void Attach(PeerConnectionManager manager)
    {
        Register(manager.Channels);
        foreach (var link in manager.Links.Where(l => l.DialledBy == manager.Self.NodeId)) _ = TryOpenAsync(manager.Channels, link);
        manager.LinkUp += link =>
        {
            if (link.DialledBy == manager.Self.NodeId) _ = TryOpenAsync(manager.Channels, link);
        };
        _ = SyncLoopAsync(stop.Token);
    }

    /// <summary>Runs one session on <paramref name="channel"/>: sends the digest, then answers digests with rows and applies the
    /// rows that arrive, until the channel ends.</summary>
    public async Task RunAsync(PeerChannel channel, CancellationToken cancel)
    {
        live[channel] = 0;
        try
        {
            await SendDigestAsync(channel, cancel);
            var theirs = new Dictionary<string, long>(StringComparer.Ordinal);
            while (await channel.ReceiveAsync(cancel) is { } bytes)
            {
                if (JsonSerializer.Deserialize<UiSyncMessage>(bytes, Json) is not { V: Version } message
                    || message.Scope != replica.Scope || message.Epoch != replica.Epoch) continue;
                if (message.Type == "digest")
                {
                    foreach (var key in message.Digest ?? []) theirs[key.Key] = key.Rev;
                    if (!message.Last) continue;
                    await SendRowsAsync(channel, Held().Where(r => !theirs.TryGetValue(r.Key, out var rev) || r.Rev > rev), cancel);
                    theirs.Clear();
                    if (message.Ask) await SendDigestAsync(channel, cancel);
                }
                else if (message.Type == "rows" && message.Rows is { Count: > 0 } rows)
                {
                    applyingFrom = channel.PeerNodeId;
                    try
                    {
                        foreach (var row in rows) replica.Apply(row);
                    }
                    finally { applyingFrom = null; }
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or ObjectDisposedException)
        {
            log?.Invoke($"ui sync with {Short(channel.PeerNodeId)} ended: {e.Message}");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally { live.TryRemove(channel, out _); }
    }

    /// <summary>The rows the store numbered that this replica holds, tombstones included; pending edits stay out.</summary>
    private List<MeshUiState.Row> Held() => [.. replica.Dump().Rows.Where(r => r.Rev > 0)];

    private async Task SendDigestAsync(PeerChannel channel, CancellationToken cancel, bool ask = false)
    {
        var (scope, epoch) = (replica.Scope, replica.Epoch);
        var keys = Held().Select(r => new UiSyncKey(r.Key, r.Rev)).ToList();
        var size = Math.Max(1, Math.Min(options.BatchRows, maxMessage / 1024));
        for (var i = 0; i == 0 || i < keys.Count; i += size)
            await SendAsync(channel, new UiSyncMessage(Version, "digest", scope, epoch, Digest: keys.Skip(i).Take(size).ToList(), Last: i + size >= keys.Count, Ask: ask && i + size >= keys.Count), cancel);
    }

    /// <summary>Sends <paramref name="rows"/> in batches of at most <see cref="UiSyncOptions.BatchRows"/> rows and half a channel
    /// message.</summary>
    private async Task SendRowsAsync(PeerChannel channel, IEnumerable<MeshUiState.Row> rows, CancellationToken cancel)
    {
        var (scope, epoch) = (replica.Scope, replica.Epoch);
        var batch = new List<MeshUiState.Row>();
        var bytes = 0;
        foreach (var row in rows)
        {
            var size = 256 + 2 * (row.Key.Length + (row.Value?.Length ?? 0) + row.SetBy.Length + (row.SetByUser?.Length ?? 0));
            if (batch.Count > 0 && (batch.Count >= options.BatchRows || bytes + size > maxMessage / 2))
            {
                await SendAsync(channel, new UiSyncMessage(Version, "rows", scope, epoch, Rows: batch), cancel);
                (batch, bytes) = ([], 0);
            }
            batch.Add(row);
            bytes += size;
        }
        if (batch.Count > 0) await SendAsync(channel, new UiSyncMessage(Version, "rows", scope, epoch, Rows: batch), cancel);
    }

    private static ValueTask SendAsync(PeerChannel channel, UiSyncMessage message, CancellationToken cancel) =>
        channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, Json), cancel);

    /// <summary>A row the replica took in (not a pending edit) goes to every link but the one it came from.</summary>
    private void OnChanged(object? sender, MeshUiReplica.Change change)
    {
        CheckEpoch();
        if (change.New is not { Rev: > 0 } row || replica.Pending(change.Key) is not null) return;
        var from = applyingFrom;
        foreach (var channel in live.Keys.Where(c => c.PeerNodeId != from)) _ = TrySendRowsAsync(channel, [row]);
    }

    /// <summary>When the replica moved to another restore epoch since the last look, asks every live channel's peer to exchange
    /// digests again in it.</summary>
    private void CheckEpoch()
    {
        var epoch = replica.Epoch;
        if (Interlocked.Exchange(ref announced, epoch) == epoch) return;
        foreach (var channel in live.Keys) _ = TrySendDigestAsync(channel);
    }

    private async Task TrySendDigestAsync(PeerChannel channel)
    {
        try { await SendDigestAsync(channel, stop.Token, ask: true); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException)
        {
            log?.Invoke($"ui sync digest to {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    private async Task TrySendRowsAsync(PeerChannel channel, IReadOnlyList<MeshUiState.Row> rows)
    {
        try { await SendRowsAsync(channel, rows, stop.Token); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException)
        {
            log?.Invoke($"ui sync to {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    private async Task TryOpenAsync(ChannelRegistry channels, IPeerLink link)
    {
        try { await OpenAsync(channels, link, stop.Token); }
        catch (Exception e) when (e is not OperationCanceledException) { log?.Invoke($"ui sync with {Short(link.PeerNodeId)} failed: {e.Message}"); }
        catch (OperationCanceledException) { }
    }

    private async Task SyncLoopAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.SyncEvery, cancel);
                replica.Sync();
                CheckEpoch();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception e) { log?.Invoke($"ui sync: reading the kept replica failed: {e.Message}"); }
        }
    }

    public void Dispose()
    {
        replica.Changed -= OnChanged;
        stop.Cancel();
        stop.Dispose();
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
