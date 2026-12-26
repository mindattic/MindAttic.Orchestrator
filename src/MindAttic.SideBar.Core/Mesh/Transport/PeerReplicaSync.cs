using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>How the ui-sync channel batches and how often it looks for rows other processes on this machine kept (M.ORCH-T3704),
/// <see cref="Mode"/>, the <c>replica.sync</c> setting (<see cref="ReplicaSyncChoice"/>, M.ORCH-T3803), and how its key-range
/// digests split (M.ORCH-T3915): a differing range into at most <see cref="Fanout"/> parts, until one side holds at most
/// <see cref="LeafKeys"/> entries in it.</summary>
public sealed record UiSyncOptions(int BatchRows, TimeSpan SyncEvery, string Mode = ReplicaSyncChoice.Default, int Fanout = 16, int LeafKeys = 64)
{
    public const int MinBatchRows = 1, MaxBatchRows = 5000, MinSyncMs = 100, MaxSyncMs = 60000;
    public const int MinFanout = 2, MaxFanout = 256, MinLeafKeys = 1, MaxLeafKeys = 5000;

    public static UiSyncOptions From(OrchestratorSettings s) => new(
        Math.Clamp(s.MeshUiPeerBatchRows, MinBatchRows, MaxBatchRows),
        TimeSpan.FromMilliseconds(Math.Clamp(s.MeshUiPeerSyncMs, MinSyncMs, MaxSyncMs)),
        ReplicaSyncChoice.Normalize(s.MeshUiReplicaSync) ?? ReplicaSyncChoice.Default,
        Math.Clamp(s.MeshUiDigestFanout, MinFanout, MaxFanout),
        Math.Clamp(s.MeshUiDigestLeafKeys, MinLeafKeys, MaxLeafKeys));

    public static UiSyncOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>One key and the revision held for it, in a <c>digest</c>.</summary>
public sealed record UiSyncKey(string Key, long Rev);

/// <summary>A key range in a <c>ranges</c> message (M.ORCH-T3915): keys from <see cref="From"/> (inclusive) up to <see cref="To"/>
/// (exclusive; null is the end), how many entries the sender holds there (a row the store numbered or a peer edit each) and a hash
/// of their keys with each row's revision and each edit's HLC.</summary>
public sealed record UiSyncRange(string From, string? To, int Count, string Hash);

/// <summary>One message of the ui-sync channel: a <c>digest</c> (part of the keys and revisions held; <see cref="Last"/> on its final
/// part, and <see cref="Ask"/> there when the sender wants the other's digest back), <c>ranges</c> (key ranges and their hashes,
/// M.ORCH-T3915), <c>rows</c> or <c>edits</c> (edits made without the store, M.ORCH-T3803), always for one scope and restore epoch,
/// or <c>topics</c> (the sender's change notices, M.ORCH-T5753), taken whatever the scope and epoch; an older node ignores those.
/// A digest with <see cref="From"/> covers only the keys from it up to <see cref="To"/>; one without, every key.</summary>
public sealed record UiSyncMessage(int V, string Type, string Scope, long Epoch, IReadOnlyList<UiSyncKey>? Digest = null,
    IReadOnlyList<MeshUiState.Row>? Rows = null, bool Last = false, bool Ask = false, IReadOnlyList<PeerEdit>? Edits = null,
    IReadOnlyList<UiSyncRange>? Ranges = null, string? From = null, string? To = null,
    IReadOnlyList<ChangeNotice?>? Topics = null);

/// <summary>
/// Carries <see cref="MeshUiReplica"/>'s rows peer to peer on the <see cref="ChannelKinds.UiSync"/> channel (M.ORCH-T3704,
/// docs/electron/mesh-transport.md section 9), beside the shared database's path rather than instead of it. The node that dialled a
/// link opens the link's one ui-sync channel; on it each side sends a digest of every row it holds (key and revision), and answers
/// the other's with the rows it holds at a higher revision or that the other lacks, so both catch up on (re)connect. After that
/// each row the replica takes in from anywhere (the store's answer, a catch-up, another process's kept copy, another peer) is sent
/// to every other link as it is taken, shown or not (M.ORCH-T4007). Only rows the store has numbered travel, never a pending edit, and they merge with
/// <see cref="MeshUiReplica.Apply(MeshUiState.Row)"/>: a key keeps the higher revision and an equal one leaves the row held, so
/// a row that arrives by both paths, or twice, changes nothing the second time. Rows and digests of another scope or restore
/// epoch are ignored, since revisions of different epochs don't compare; when the replica's epoch changes, its ranges go again on every
/// live channel, so two nodes that move to a new epoch one after the other still catch up (M.ORCH-T3802).
/// Edits the store hasn't answered travel as <see cref="PeerEdit"/>s stamped by this node's <see cref="HlcClock"/> (M.ORCH-T3803):
/// every one with <c>replica.sync = peer</c>, and with <c>both</c> those waiting while the store can't be reached. Each side sends the
/// ones it holds after its digest, a received one moves the clock past its reading, and one the replica takes goes on to the other
/// links, so they reach every node and the higher reading wins everywhere. Anti-entropy goes by key ranges (M.ORCH-T3915): on
/// (re)connect, an epoch change or <see cref="CatchUp"/> a side sends <c>ranges</c>, its sorted keys split into at most
/// <see cref="UiSyncOptions.Fanout"/> ranges, each with a hash of its rows' revisions and its peer edits' readings; the other
/// skips a range whose hash matches its own, splits one that differs by its own keys and sends those back, and once either side
/// holds at most <see cref="UiSyncOptions.LeafKeys"/> entries in it sends a digest of just that range asking for the other's,
/// so each side then sends only that range's rows and edits the other lacks. A digest without a range (an older node's) is
/// answered as before, over every key, and marks the link's peer as an older node, which ignores ranges (M.ORCH-T4008): this side
/// sends it the digest of every key back once, and on an epoch change or <see cref="CatchUp"/> that digest asking for its own
/// instead of ranges. With <c>peer</c> the store never answers them, so a
/// stamped edit leaves the outbox and stands as the peer edit (M.ORCH-T3913). As an <see cref="IReplicaSync"/>, <see cref="Flush"/>
/// stamps and <see cref="CatchUp"/> re-reads the kept copy and asks every live peer for its digest. Each message of a peer's that
/// changes what the replica holds raises <see cref="Absorbed"/> (M.ORCH-T4209). Each side also sends its machine's
/// <see cref="Topics"/> on the channel, the latest of each as it opens and then those that move (M.ORCH-T5753). A link with a
/// member's own node on it has no ui-sync channel (<see cref="MemberNodeScope"/>), so no other machine's topics reach one.
/// </summary>
public sealed class PeerReplicaSync : IReplicaSync, IDisposable
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [ThreadStatic] private static string? applyingFrom;

    private readonly MeshUiReplica replica;
    private readonly UiSyncOptions options;
    private readonly Action<string>? log;
    private readonly ConcurrentDictionary<PeerChannel, byte> live = new();
    private readonly ConcurrentDictionary<PeerChannel, byte> older = new();
    private readonly ConcurrentDictionary<Guid, byte> stamped = new();
    private HlcClock clock;
    private readonly CancellationTokenSource stop = new();
    private int maxMessage = ChannelOptions.Default.MaxMessage;
    private long announced, rowsSent, keysSent;

    /// <summary><paramref name="node"/> names this node in the HLC readings of its edits (the machine name when not given;
    /// <see cref="Attach"/> uses the links' node id).</summary>
    public PeerReplicaSync(MeshUiReplica replica, UiSyncOptions? options = null, Action<string>? log = null, string? node = null)
    {
        this.replica = replica;
        this.options = options ?? UiSyncOptions.Default;
        this.log = log;
        clock = new(node ?? Environment.MachineName);
        announced = replica.Epoch;
        replica.Changed += OnChanged;
        replica.Took += OnTook;
        replica.OfflineChanged += OnOfflineChanged;
    }

    /// <summary>How many rows this side has sent, and how many keys in its digests.</summary>
    public long RowsSent => Interlocked.Read(ref rowsSent);

    public long DigestKeysSent => Interlocked.Read(ref keysSent);

    /// <summary>Raised when a peer's <c>rows</c> or <c>edits</c> message changed what the replica holds (M.ORCH-T4209), after its
    /// kept copy has them, on the thread that applied them: the highest revision among the rows taken (null for edits, which
    /// the store never numbered) and the replica's restore epoch. The gateway puts a <c>mesh-ui</c> hint on this machine's bus
    /// for each, so the dashboards and the daemon read the kept copy at once instead of at their next timed pass.</summary>
    public event Action<long?, long>? Absorbed;

    /// <summary>This machine's topics for the peers (M.ORCH-T5753); null sends none.</summary>
    public PeerTopics? Topics { get; init; }

    /// <summary>Raised with a peer's node id and the change notices it sent, as they came (<see cref="PeerTopics.From"/>).</summary>
    public event Action<string, IReadOnlyList<ChangeNotice?>>? TopicsCame;

    private void RaiseTopics(string peerNodeId, IReadOnlyList<ChangeNotice?> notices)
    {
        try { TopicsCame?.Invoke(peerNodeId, notices); }
        catch (Exception e) when (e is not OutOfMemoryException) { log?.Invoke($"ui sync: taking a peer's topics failed: {e.Message}"); }
    }

    private async Task FollowTopicsAsync(PeerChannel channel, PeerTopics topics, CancellationToken cancel)
    {
        try { await topics.FollowAsync(async notices => await SendAsync(channel, new UiSyncMessage(Version, "topics", replica.Scope, replica.Epoch, Topics: notices), cancel), cancel); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or ArgumentOutOfRangeException)
        {
            log?.Invoke($"ui sync topics to {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    private void RaiseAbsorbed(long? rev)
    {
        try { Absorbed?.Invoke(rev, replica.Epoch); }
        catch (Exception e) when (e is not OutOfMemoryException) { log?.Invoke($"ui sync: hinting this machine of a peer's change failed: {e.Message}"); }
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
        clock = new(manager.Self.NodeId);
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
        using var writing = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var outbox = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        outboxes[channel] = outbox;
        _ = DrainAsync(channel, outbox.Reader, writing.Token);
        live[channel] = 0;
        if (Topics is { } topics) _ = FollowTopicsAsync(channel, topics, writing.Token);
        try
        {
            StampPending();
            await SendRangesAsync(channel, cancel);
            var theirs = new Dictionary<(string?, string?), Dictionary<string, long>>();
            while (await channel.ReceiveAsync(cancel) is { } bytes)
            {
                if (JsonSerializer.Deserialize<UiSyncMessage>(bytes, Json) is not { V: Version } message) continue;
                if (message.Type == "topics")
                {
                    if (message.Topics is { Count: > 0 } notices) RaiseTopics(channel.PeerNodeId, notices);
                    continue;
                }
                if (message.Scope != replica.Scope) continue;
                var found = message.Type == "digest" && message.From is null && older.TryAdd(channel, 0);
                if (message.Epoch != replica.Epoch) continue;
                if (message.Type == "digest")
                {
                    var range = (message.From, message.To);
                    if (!theirs.TryGetValue(range, out var keys)) theirs[range] = keys = new(StringComparer.Ordinal);
                    foreach (var key in message.Digest ?? []) keys[key.Key] = key.Rev;
                    if (!message.Last) continue;
                    theirs.Remove(range);
                    var (from, to) = (message.From ?? "", message.To);
                    var dump = replica.Dump();
                    if (dump.Epoch != message.Epoch) continue;
                    await SendRowsAsync(channel, dump.Rows.Where(r => r.Rev > 0 && In(r.Key, from, to) && (!keys.TryGetValue(r.Key, out var rev) || r.Rev > rev)), cancel, dump.Epoch);
                    if (replica.PeerEdits.Where(e => In(e.Key, from, to)).ToList() is { Count: > 0 } held) await SendEditsAsync(channel, held, cancel);
                    if (message.From is null && (message.Ask || found)) await SendDigestAsync(channel, cancel);
                    else if (message.Ask) await SendDigestAsync(channel, Entries(from, to), from, to, false, cancel);
                }
                else if (message.Type == "ranges" && message.Ranges is { Count: > 0 } ranges)
                {
                    var split = new List<UiSyncRange>();
                    foreach (var range in ranges)
                    {
                        var mine = Entries(range.From, range.To);
                        if (mine.Count == range.Count && Hash(mine) == range.Hash) continue;
                        if (range.Count <= options.LeafKeys || mine.Count <= options.LeafKeys || mine.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count() < 2)
                            await SendDigestAsync(channel, mine, range.From, range.To, true, cancel);
                        else split.AddRange(Split(mine, range.From, range.To));
                    }
                    await SendRangesAsync(channel, split, cancel);
                }
                else if (message.Type == "rows" && message.Rows is { Count: > 0 } rows)
                {
                    long? took = null;
                    applyingFrom = channel.PeerNodeId;
                    try
                    {
                        foreach (var row in rows)
                            if (replica.Apply(row).Count > 0) took = Math.Max(took ?? 0, row.Rev);
                    }
                    finally { applyingFrom = null; }
                    if (took is not null) RaiseAbsorbed(took);
                }
                else if (message.Type == "edits" && message.Edits is { Count: > 0 } edits)
                {
                    var taken = new List<PeerEdit>();
                    foreach (var edit in edits)
                    {
                        clock.Observe(edit.Hlc);
                        if (replica.Apply(edit)) taken.Add(edit);
                    }
                    if (taken.Count > 0)
                    {
                        Gossip(taken, channel.PeerNodeId);
                        RaiseAbsorbed(null);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or ObjectDisposedException or ArgumentOutOfRangeException)
        {
            log?.Invoke($"ui sync with {Short(channel.PeerNodeId)} ended: {e.Message}");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            live.TryRemove(channel, out _);
            older.TryRemove(channel, out _);
            outboxes.TryRemove(channel, out _);
            outbox.Writer.TryComplete();
            await writing.CancelAsync();
        }
    }

    /// <summary>
    /// Each live session's outgoing messages, in order (M.ORCH-T5468). Sends were awaited inside the receive loop, and both carriers
    /// grant send credit only as the peer reads: two nodes answering each other's digest at once with more than a window unread
    /// each waited on the other and neither read again. Now the loop only queues, and <see cref="DrainAsync"/> writes.
    /// </summary>
    private readonly ConcurrentDictionary<PeerChannel, System.Threading.Channels.Channel<byte[]>> outboxes = new();

    /// <summary>Writes <paramref name="channel"/>'s queued messages in order until the session ends; a write that fails ends the
    /// channel, so its receive loop ends as an inline send's failure used to end it.</summary>
    private async Task DrainAsync(PeerChannel channel, System.Threading.Channels.ChannelReader<byte[]> queued, CancellationToken cancel)
    {
        try
        {
            await foreach (var bytes in queued.ReadAllAsync(cancel).ConfigureAwait(false))
                await channel.SendAsync(bytes, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException or ArgumentOutOfRangeException)
        {
            log?.Invoke($"ui sync to {Short(channel.PeerNodeId)} failed: {e.Message}");
            await channel.DisposeAsync().ConfigureAwait(false);
        }
    }

    public int Flush() => StampPending();

    public IReadOnlyList<MeshUiReplica.Change> CatchUp()
    {
        var changes = replica.Sync();
        foreach (var channel in live.Keys) _ = TrySendRangesAsync(channel);
        return changes;
    }

    /// <summary>The rows the store numbered that this replica holds, tombstones included; pending edits stay out.</summary>
    private List<MeshUiState.Row> Held() => [.. replica.Dump().Rows.Where(r => r.Rev > 0)];

    private static bool In(string key, string from, string? to) =>
        string.CompareOrdinal(key, from) >= 0 && (to is null || string.CompareOrdinal(key, to) < 0);

    /// <summary>One held entry of a key range: a row the store numbered (<see cref="Rev"/>) or a peer edit (<see cref="Hlc"/>).</summary>
    internal readonly record struct Entry(string Key, long Rev, Hlc? Hlc);

    /// <summary>The entries held for keys from <paramref name="from"/> up to <paramref name="to"/>, by key (ordinal), a key's row
    /// before its edit.</summary>
    internal List<Entry> Entries(string from, string? to) =>
    [
        .. Held().Where(r => In(r.Key, from, to)).Select(r => new Entry(r.Key, r.Rev, null))
            .Concat(replica.PeerEdits.Where(e => In(e.Key, from, to)).Select(e => new Entry(e.Key, 0, e.Hlc)))
            .OrderBy(e => e.Key, StringComparer.Ordinal).ThenBy(e => e.Hlc is null ? 0 : 1)
    ];

    /// <summary>A hash of <paramref name="entries"/>, in their order: each key with its row's revision or its edit's reading.</summary>
    internal static string Hash(IEnumerable<Entry> entries)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var e in entries)
            sha.AppendData(Encoding.UTF8.GetBytes(e.Hlc is { } h ? $"{e.Key}\0e{h.Wall}.{h.Counter}.{h.Node}\n" : $"{e.Key}\0r{e.Rev}\n"));
        return Convert.ToHexString(sha.GetHashAndReset(), 0, 8);
    }

    /// <summary>Splits <paramref name="entries"/>, sorted, of the range from <paramref name="from"/> up to <paramref name="to"/> into
    /// at most <see cref="UiSyncOptions.Fanout"/> ranges that together cover it, bounded at their keys (never between one key's
    /// entries); one range when there are none.</summary>
    internal List<UiSyncRange> Split(List<Entry> entries, string from, string? to)
    {
        var keys = entries.Select(e => e.Key).Distinct(StringComparer.Ordinal).ToList();
        var parts = Math.Max(1, Math.Min(options.Fanout, keys.Count));
        var ranges = new List<UiSyncRange>(parts);
        for (var p = 0; p < parts; p++)
        {
            var lo = p == 0 ? from : keys[p * keys.Count / parts];
            var hi = p == parts - 1 ? to : keys[(p + 1) * keys.Count / parts];
            var slice = entries.Where(e => In(e.Key, lo, hi)).ToList();
            ranges.Add(new(lo, hi, slice.Count, Hash(slice)));
        }
        return ranges;
    }

    /// <summary>Sends every key held as <c>ranges</c>, for the other side to compare with its own.</summary>
    private Task SendRangesAsync(PeerChannel channel, CancellationToken cancel) => SendRangesAsync(channel, Split(Entries("", null), "", null), cancel);

    private async Task SendRangesAsync(PeerChannel channel, List<UiSyncRange> ranges, CancellationToken cancel)
    {
        var (scope, epoch) = (replica.Scope, replica.Epoch);
        foreach (var batch in ranges.Chunk(Math.Max(1, Math.Min(options.BatchRows, maxMessage / 1024))))
            await SendAsync(channel, new UiSyncMessage(Version, "ranges", scope, epoch, Ranges: batch), cancel);
    }

    /// <summary>Sends the revisions of the rows among <paramref name="entries"/> as the digest of the range from
    /// <paramref name="from"/> up to <paramref name="to"/>, asking for the other's back when <paramref name="ask"/>.</summary>
    private async Task SendDigestAsync(PeerChannel channel, List<Entry> entries, string from, string? to, bool ask, CancellationToken cancel)
    {
        var (scope, epoch) = (replica.Scope, replica.Epoch);
        var keys = entries.Where(e => e.Hlc is null).Select(e => new UiSyncKey(e.Key, e.Rev)).ToList();
        var size = Math.Max(1, Math.Min(options.BatchRows, maxMessage / 1024));
        Interlocked.Add(ref keysSent, keys.Count);
        for (var i = 0; i == 0 || i < keys.Count; i += size)
            await SendAsync(channel, new UiSyncMessage(Version, "digest", scope, epoch, Digest: keys.Skip(i).Take(size).ToList(),
                Last: i + size >= keys.Count, Ask: ask && i + size >= keys.Count, From: from, To: to), cancel);
    }

    /// <summary>The digest of every key, without a range, as an older node sends and asks for, asking for its digest back when
    /// <paramref name="ask"/>.</summary>
    private async Task SendDigestAsync(PeerChannel channel, CancellationToken cancel, bool ask = false)
    {
        var (scope, epoch) = (replica.Scope, replica.Epoch);
        var keys = Held().Select(r => new UiSyncKey(r.Key, r.Rev)).ToList();
        var size = Math.Max(1, Math.Min(options.BatchRows, maxMessage / 1024));
        Interlocked.Add(ref keysSent, keys.Count);
        for (var i = 0; i == 0 || i < keys.Count; i += size)
            await SendAsync(channel, new UiSyncMessage(Version, "digest", scope, epoch, Digest: keys.Skip(i).Take(size).ToList(),
                Last: i + size >= keys.Count, Ask: ask && i + size >= keys.Count), cancel);
    }

    /// <summary>Sends <paramref name="rows"/> in batches of at most <see cref="UiSyncOptions.BatchRows"/> rows and half a channel
    /// message, labelled with <paramref name="epoch"/>, the epoch they were read in (the replica's now when not given).</summary>
    private async Task SendRowsAsync(PeerChannel channel, IEnumerable<MeshUiState.Row> rows, CancellationToken cancel, long? epoch = null)
    {
        var (scope, readIn) = (replica.Scope, epoch ?? replica.Epoch);
        var batch = new List<MeshUiState.Row>();
        var bytes = 0;
        foreach (var row in rows)
        {
            Interlocked.Increment(ref rowsSent);
            var size = 256 + 2 * (row.Key.Length + (row.Value?.Length ?? 0) + row.SetBy.Length + (row.SetByUser?.Length ?? 0));
            if (size > maxMessage / 2 && TooBig(new UiSyncMessage(Version, "rows", scope, readIn, Rows: [row]), row.Key)) continue;
            if (batch.Count > 0 && (batch.Count >= options.BatchRows || bytes + size > maxMessage / 2))
            {
                await SendAsync(channel, new UiSyncMessage(Version, "rows", scope, readIn, Rows: batch), cancel);
                (batch, bytes) = ([], 0);
            }
            batch.Add(row);
            bytes += size;
        }
        if (batch.Count > 0) await SendAsync(channel, new UiSyncMessage(Version, "rows", scope, readIn, Rows: batch), cancel);
    }

    /// <summary>Sends <paramref name="edits"/> in batches of at most <see cref="UiSyncOptions.BatchRows"/> edits and half a channel
    /// message, as rows go; an edit too big for one message on its own is left to the store (bughunt M.ORCH-T5465).</summary>
    private async Task SendEditsAsync(PeerChannel channel, IReadOnlyList<PeerEdit> edits, CancellationToken cancel)
    {
        var (scope, epoch) = (replica.Scope, replica.Epoch);
        var most = Math.Max(1, Math.Min(options.BatchRows, maxMessage / 1024));
        var batch = new List<PeerEdit>();
        var bytes = 0;
        foreach (var edit in edits)
        {
            var size = 256 + 2 * (edit.Key.Length + (edit.Value?.Length ?? 0) + edit.Writer.Length);
            if (size > maxMessage / 2 && TooBig(new UiSyncMessage(Version, "edits", scope, epoch, Edits: [edit]), edit.Key)) continue;
            if (batch.Count > 0 && (batch.Count >= most || bytes + size > maxMessage / 2))
            {
                await SendAsync(channel, new UiSyncMessage(Version, "edits", scope, epoch, Edits: batch), cancel);
                (batch, bytes) = ([], 0);
            }
            batch.Add(edit);
            bytes += size;
        }
        if (batch.Count > 0) await SendAsync(channel, new UiSyncMessage(Version, "edits", scope, epoch, Edits: batch), cancel);
    }

    /// <summary>Whether <paramref name="message"/>, one row or edit alone, is over the channel's largest message (bughunt
    /// M.ORCH-T5465): framing refuses it, which ended the link's ui-sync session. Logged once per key; the store still carries it.</summary>
    private bool TooBig(UiSyncMessage message, string key)
    {
        var length = JsonSerializer.SerializeToUtf8Bytes(message, Json).Length;
        if (length <= maxMessage) return false;
        if (tooBig.TryAdd(key, 0)) log?.Invoke($"ui sync: {key} ({length} bytes) is over the {maxMessage}-byte channel message; not sent to peers");
        return true;
    }

    private readonly ConcurrentDictionary<string, byte> tooBig = new(StringComparer.Ordinal);

    /// <summary>Stamps each edit the store hasn't answered that should travel (every one with <c>peer</c>, with <c>both</c> only while
    /// the store can't be reached: this replica says it is offline, or a send of the edit failed) as a <see cref="PeerEdit"/>, once per op, and sends the ones the replica takes to every link.
    /// With <c>peer</c> each stamped edit then leaves the outbox. Answers how many were stamped.</summary>
    private int StampPending()
    {
        replica.Withhold();
        var outbox = replica.Outbox;
        foreach (var id in stamped.Keys.Where(id => !outbox.Any(o => o.OpId == id))) stamped.TryRemove(id, out _);
        if (options.Mode == ReplicaSyncChoice.Sql) return 0;
        var peerOnly = options.Mode == ReplicaSyncChoice.Peer;
        var all = peerOnly || replica.Offline;
        var taken = new List<PeerEdit>();
        var count = 0;
        foreach (var op in outbox.Where(o => (all || o.Attempts > 0) && stamped.TryAdd(o.OpId, 0)))
        {
            var edit = new PeerEdit(op.Key, op.Deleted ? null : op.Value, op.BaseRev, clock.Node, clock.Now(), op.OpId, op.At);
            if (replica.Apply(edit)) taken.Add(edit);
            if (peerOnly) replica.Settle(op.OpId);
            count++;
        }
        if (taken.Count > 0) Gossip(taken, null);
        return count;
    }

    private void Gossip(IReadOnlyList<PeerEdit> edits, string? from)
    {
        foreach (var channel in live.Keys.Where(c => c.PeerNodeId != from)) _ = TrySendEditsAsync(channel, edits);
    }

    private async Task TrySendEditsAsync(PeerChannel channel, IReadOnlyList<PeerEdit> edits)
    {
        try { await SendEditsAsync(channel, edits, stop.Token); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException or ArgumentOutOfRangeException)
        {
            log?.Invoke($"ui sync edits to {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    /// <summary>Queues <paramref name="message"/> on <paramref name="channel"/>'s session (M.ORCH-T5468), or writes it when the channel has
    /// none; one over the channel's largest message throws here, as framing would.</summary>
    private ValueTask SendAsync(PeerChannel channel, UiSyncMessage message, CancellationToken cancel)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (!outboxes.TryGetValue(channel, out var outbox)) return channel.SendAsync(bytes, cancel);
        if (bytes.Length > channel.MaxMessage)
            throw new ArgumentOutOfRangeException(nameof(message), $"a channel message of {bytes.Length} bytes is over the {channel.MaxMessage}-byte limit");
        if (!outbox.Writer.TryWrite(bytes)) throw new ObjectDisposedException(nameof(PeerChannel), "the ui-sync session ended");
        return ValueTask.CompletedTask;
    }

    private void OnChanged(object? sender, MeshUiReplica.Change change)
    {
        CheckEpoch();
        if (replica.Pending(change.Key) is not null) StampPending();
    }

    /// <summary>Every row the store numbered that the replica took in goes to every link but the one it came from, even one a peer or
    /// pending edit stands over (M.ORCH-T4007); a row already held is not taken again, so none loops.</summary>
    private void OnTook(object? sender, IReadOnlyList<MeshUiState.Row> rows)
    {
        CheckEpoch();
        if (rows.Where(r => r.Rev > 0).ToList() is not { Count: > 0 } taken) return;
        var from = applyingFrom;
        foreach (var channel in live.Keys.Where(c => c.PeerNodeId != from)) _ = TrySendRowsAsync(channel, taken);
    }

    private void OnOfflineChanged(object? sender, bool offline)
    {
        if (offline) StampPending();
    }

    /// <summary>When the replica moved to another restore epoch since the last look, sends every live channel's peer its ranges
    /// again in it.</summary>
    private void CheckEpoch()
    {
        var epoch = replica.Epoch;
        if (Interlocked.Exchange(ref announced, epoch) == epoch) return;
        foreach (var channel in live.Keys) _ = TrySendRangesAsync(channel);
    }

    /// <summary>Sends <paramref name="channel"/>'s peer this side's ranges, or to an older node (M.ORCH-T4008), which ignores ranges,
    /// the digest of every key asking for its own back.</summary>
    private async Task TrySendRangesAsync(PeerChannel channel)
    {
        try
        {
            if (older.ContainsKey(channel)) await SendDigestAsync(channel, stop.Token, ask: true);
            else await SendRangesAsync(channel, stop.Token);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException or ArgumentOutOfRangeException)
        {
            log?.Invoke($"ui sync ranges to {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    private async Task TrySendRowsAsync(PeerChannel channel, IReadOnlyList<MeshUiState.Row> rows)
    {
        try { await SendRowsAsync(channel, rows, stop.Token); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException or ArgumentOutOfRangeException)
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
                StampPending();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception e) { log?.Invoke($"ui sync: reading the kept replica failed: {e.Message}"); }
        }
    }

    public void Dispose()
    {
        replica.Changed -= OnChanged;
        replica.Took -= OnTook;
        replica.OfflineChanged -= OnOfflineChanged;
        stop.Cancel();
        stop.Dispose();
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
