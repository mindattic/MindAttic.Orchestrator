using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using System.Text.Json;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3704: MeshUiReplica rows synced peer to peer on the ui-sync channel over an in-memory WSS link: both sides catch
/// up from each other's digest on connect, a row taken in later reaches the peer, a row delivered by both the peer and the shared
/// database's path is applied once, an equal revision leaves the held row (the replica's rule), and another epoch's rows are ignored.
/// M.ORCH-T3802: hosted as the Gateway hosts it (attached to two link managers, each replica on its node's kept copy), a row one
/// node's dashboard keeps reaches the other's kept copy after both move to a new epoch one after the other; the two settings reach
/// the Gateway as --mesh-* arguments. M.ORCH-T3803: HLC readings order and never go back; an edit made without the store travels as
/// a peer edit (with replica.sync = peer at once, with both once a send to the store failed), the higher HLC wins, and the store's row
/// above its base replaces it. M.ORCH-T3913: with peer the store's path (SqlReplicaSync) isn't there and a stamped edit leaves the
/// outbox. M.ORCH-T3915: key-range digests split where hashes differ, so one differing key sends only its range's rows, and the
/// two digest settings reach the Gateway. M.ORCH-T4008: a node linked to an older one, which sends only per-key digests and
/// ignores ranges, still converges both ways, on connect and on CatchUp. M.ORCH-T4018: a row another process kept, which a node's
/// replica takes in when it next keeps its own copy, reaches the peer without CatchUp or a reconnect.</summary>
public sealed class MeshPeerReplicaSyncTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private const string KeyA = "banner/peer-sync", KeyB = "presence/peer-sync";

    private static MeshUiState.Row Row(string key, string value, long rev, string by = "desk") =>
        new(MeshUiState.OwnerScope, key, value, false, rev, Guid.NewGuid(), by, null, DateTime.UtcNow);

    private static MeshUiReplica Replica(long epoch, params MeshUiState.Row[] rows)
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(new MeshUiState.Batch(epoch, 0, rows.Length == 0 ? 0 : rows.Max(r => r.Rev), rows));
        return replica;
    }

    private static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow + Wait;
        while (!done())
        {
            if (DateTime.UtcNow > until) Assert.Fail("the replicas didn't converge in time");
            await Task.Delay(20);
        }
    }

    private static async Task<(PeerReplicaSync One, PeerReplicaSync Two, IAsyncDisposable[] Links)> Connect(MeshUiReplica one, MeshUiReplica two,
        UiSyncOptions? options = null)
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        var serving = new ChannelRegistry(ChannelOptions.Default);
        var syncTwo = new PeerReplicaSync(two, options, node: "two");
        syncTwo.Register(serving);
        _ = serving.ServeAsync(accepted);
        var syncOne = new PeerReplicaSync(one, options, node: "one");
        _ = syncOne.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled);
        return (syncOne, syncTwo, [dialled, accepted]);
    }

    private static string? ValueOf(MeshUiReplica replica, string key) => replica.Value(key);

    [Test]
    public void TestKeys_AreShared() => Assert.That(MeshUiKeys.IsShared(KeyA) && MeshUiKeys.IsShared(KeyB), Is.True);

    [Test]
    public async Task Connect_BothSidesCatchUpFromTheirDigests()
    {
        var one = Replica(1, Row(KeyA, "\"a-new\"", 7), Row(KeyB, "\"b-old\"", 2));
        var two = Replica(1, Row(KeyA, "\"a-old\"", 3), Row(KeyB, "\"b-new\"", 9));
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            await Until(() => ValueOf(one, KeyB) == "\"b-new\"" && ValueOf(two, KeyA) == "\"a-new\"");
            Assert.That(ValueOf(one, KeyA), Is.EqualTo("\"a-new\""));
            Assert.That(ValueOf(two, KeyB), Is.EqualTo("\"b-new\""));
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task Incremental_ARowTakenInLaterReachesThePeerOnce_EvenWhenTheSqlPathDeliversItToo()
    {
        var one = Replica(4);
        var two = Replica(4);
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            var changes = 0;
            two.Changed += (_, c) => { if (c.Key == KeyA) Interlocked.Increment(ref changes); };
            await Task.Delay(200);
            var row = Row(KeyA, "\"x\"", 11);
            one.Apply(row);
            await Until(() => ValueOf(two, KeyA) == "\"x\"");
            Assert.That(two.Apply(row), Is.Empty, "the same row from the shared database changes nothing");
            await Task.Delay(200);
            Assert.That(changes, Is.EqualTo(1));
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task Ranges_OneDifferingKeySendsOnlyThatRangesRows()
    {
        var keys = Enumerable.Range(0, 300).Select(i => $"banner/range-{i:D3}").ToList();
        Assert.That(keys.All(MeshUiKeys.IsShared), Is.True);
        var one = Replica(4, [.. keys.Select((k, i) => Row(k, "\"same\"", i + 1))]);
        var two = Replica(4, [.. keys.Select((k, i) => k == keys[150] ? Row(k, "\"newer\"", 500) : Row(k, "\"same\"", i + 1))]);
        var options = UiSyncOptions.Default with { Fanout = 4, LeafKeys = 8 };
        var (s1, s2, links) = await Connect(one, two, options);
        try
        {
            await Until(() => ValueOf(one, keys[150]) == "\"newer\"");
            await Task.Delay(300);
            Assert.That(s1.RowsSent, Is.Zero, "the other side held nothing this one lacked");
            Assert.That(s2.RowsSent, Is.InRange(1, 2), "only the differing key's row, once per side's ranges at most");
            Assert.That(s1.DigestKeysSent + s2.DigestKeysSent, Is.LessThanOrEqualTo(4 * options.LeafKeys), "digests only at the leaves");
            Assert.That(one.Rows.Values.Select(r => (r.Key, r.Rev)), Is.EquivalentTo(two.Rows.Values.Select(r => (r.Key, r.Rev))));
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task OlderPeer_PerKeyDigestsConvergeBothWays()
    {
        var mine = Replica(4, Row(KeyA, "\"a-new\"", 7), Row(KeyB, "\"b-old\"", 2));
        var theirs = Replica(4, Row(KeyA, "\"a-old\"", 3), Row(KeyB, "\"b-new\"", 9));
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        var serving = new ChannelRegistry(ChannelOptions.Default);
        serving.Register(ChannelKinds.UiSync, (channel, cancel) => OlderNodeAsync(theirs, channel, cancel));
        _ = serving.ServeAsync(accepted);
        using var sync = new PeerReplicaSync(mine, node: "new");
        _ = sync.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled);
        try
        {
            await Until(() => ValueOf(mine, KeyB) == "\"b-new\"" && ValueOf(theirs, KeyA) == "\"a-new\"");
            theirs.Apply(Row(KeyB, "\"b-later\"", 10));
            ((IReplicaSync)sync).CatchUp();
            await Until(() => ValueOf(mine, KeyB) == "\"b-later\"");
        }
        finally
        {
            await dialled.DisposeAsync();
            await accepted.DisposeAsync();
        }
    }

    /// <summary>The ui-sync side of a node from before key ranges (M.ORCH-T3915): its digest of every key on connect, rows for a
    /// digest's last part and its own digest back when asked; ranges are ignored.</summary>
    private static async Task OlderNodeAsync(MeshUiReplica replica, PeerChannel channel, CancellationToken cancel)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Task Send(UiSyncMessage message) => channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, json), cancel).AsTask();
        Task Digest() => Send(new(PeerReplicaSync.Version, "digest", replica.Scope, replica.Epoch,
            Digest: [.. replica.Dump().Rows.Select(r => new UiSyncKey(r.Key, r.Rev))], Last: true));
        try
        {
            await Digest();
            var held = new Dictionary<string, long>(StringComparer.Ordinal);
            while (await channel.ReceiveAsync(cancel) is { } bytes)
            {
                var message = JsonSerializer.Deserialize<UiSyncMessage>(bytes, json)!;
                if (message.Type == "digest")
                {
                    foreach (var key in message.Digest ?? []) held[key.Key] = key.Rev;
                    if (!message.Last) continue;
                    var rows = replica.Dump().Rows.Where(r => !held.TryGetValue(r.Key, out var rev) || r.Rev > rev).ToList();
                    held.Clear();
                    if (rows.Count > 0) await Send(new(PeerReplicaSync.Version, "rows", replica.Scope, replica.Epoch, Rows: rows));
                    if (message.Ask) await Digest();
                }
                else if (message.Type == "rows") foreach (var row in message.Rows ?? []) replica.Apply(row);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    [Test]
    public void Ranges_SplitCoversTheRangeAtKeyBounds()
    {
        var replica = Replica(1, [.. Enumerable.Range(0, 10).Select(i => Row($"banner/split-{i}", "\"v\"", i + 1))]);
        using var sync = new PeerReplicaSync(replica, UiSyncOptions.Default with { Fanout = 3 });
        var entries = sync.Entries("", null);
        var ranges = sync.Split(entries, "", null);
        Assert.That(ranges, Has.Count.EqualTo(3));
        Assert.That(ranges[0].From, Is.EqualTo(""));
        Assert.That(ranges[^1].To, Is.Null);
        for (var i = 1; i < ranges.Count; i++) Assert.That(ranges[i].From, Is.EqualTo(ranges[i - 1].To));
        Assert.That(ranges.Sum(r => r.Count), Is.EqualTo(10));
        Assert.That(sync.Split([], "banner/a", "banner/b"), Is.EqualTo(new[] { new UiSyncRange("banner/a", "banner/b", 0, PeerReplicaSync.Hash([])) }));
    }

    [Test]
    public void TheDigestSettingsReachTheGateway()
    {
        var sync = UiSyncOptions.From(new OrchestratorSettings { MeshUiDigestFanout = 8, MeshUiDigestLeafKeys = 32 });
        Assert.That((sync.Fanout, sync.LeafKeys), Is.EqualTo((8, 32)));
        Assert.That(UiSyncOptions.From(new OrchestratorSettings { MeshUiDigestFanout = 1, MeshUiDigestLeafKeys = 0 }) is { Fanout: UiSyncOptions.MinFanout, LeafKeys: UiSyncOptions.MinLeafKeys });
        Assert.That(GatewayOptions.Parse(new GatewaySettings { MeshUiSync = sync }.Arguments(), out _)!.MeshUiSync, Is.EqualTo(sync));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-digest-fanout", "1"], out _), Is.Null);
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-digest-leaf-keys", "5001"], out _), Is.Null);
    }

    [Test]
    public void Hlc_ReadingsNeverGoBack_AndStayAheadOfWhatWasObserved()
    {
        var at = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var clock = new HlcClock("one", () => at);
        var first = clock.Now();
        var second = clock.Now();
        Assert.That(second.CompareTo(first), Is.GreaterThan(0), "same millisecond: the counter moves");
        var remote = new Hlc(first.Wall + 60_000, 5, "two");
        clock.Observe(remote);
        Assert.That(clock.Now().CompareTo(remote), Is.GreaterThan(0), "a peer's clock ahead: the next reading still orders after it");
        Assert.That(new Hlc(1, 0, "b").CompareTo(new Hlc(1, 0, "a")), Is.GreaterThan(0), "equal readings order by node");
    }

    [Test]
    public void PeerEdit_TheHigherHlcWins_AndTheStoresRowAboveItsBaseReplacesIt()
    {
        var replica = Replica(2, Row(KeyA, "\"stored\"", 5));
        PeerEdit Edit(string value, long wall, long baseRev = 5) => new(KeyA, value, baseRev, "n", new Hlc(wall, 0, "n"), Guid.NewGuid(), DateTime.UtcNow);
        Assert.That(replica.Apply(Edit("\"late\"", 20)), Is.True);
        Assert.That(replica.Apply(Edit("\"early\"", 10)), Is.False, "a lower HLC loses");
        Assert.That(replica.Apply(Edit("\"stale\"", 30, baseRev: 4)), Is.False, "made on a revision the store has passed");
        Assert.That(ValueOf(replica, KeyA), Is.EqualTo("\"late\""));
        replica.Apply(Row(KeyA, "\"newer\"", 6));
        Assert.That(ValueOf(replica, KeyA), Is.EqualTo("\"newer\""));
        Assert.That(replica.Peer(KeyA), Is.Null);
    }

    [Test]
    public async Task PeerMode_AnEditWithoutTheStoreReachesThePeer()
    {
        var one = Replica(3, Row(KeyA, "\"stored\"", 2));
        var two = Replica(3, Row(KeyA, "\"stored\"", 2));
        var (s1, s2, links) = await Connect(one, two, UiSyncOptions.Default with { Mode = ReplicaSyncChoice.Peer });
        try
        {
            await Task.Delay(200);
            one.Edit(KeyA, "\"peer\"");
            await Until(() => ValueOf(two, KeyA) == "\"peer\"");
            Assert.That(two.Peer(KeyA)?.Writer, Is.EqualTo("one"));
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public void PeerMode_TheStoreIsLeftAlone_AndAStampedEditLeavesTheOutbox()
    {
        var state = new MeshUiState(new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "rig"));
        var replica = Replica(3, Row(KeyA, "\"stored\"", 2));
        Assert.That(SqlReplicaSync.For(replica, new OrchestratorSettings { MeshUiReplicaSync = "peer" }, state), Is.Null);
        Assert.That(SqlReplicaSync.For(replica, new OrchestratorSettings { MeshUiReplicaSync = "sql" }, state), Is.Not.Null);
        Assert.That(SqlReplicaSync.For(replica, new OrchestratorSettings(), state), Is.Not.Null, "both, the default, still uses the store");
        Assert.That(SqlReplicaSync.For(replica, new OrchestratorSettings(), null), Is.Null, "outside a mesh");

        using var sync = new PeerReplicaSync(replica, UiSyncOptions.Default with { Mode = ReplicaSyncChoice.Peer }, node: "one");
        replica.Edit(KeyA, "\"peer\"");
        Assert.That(replica.Outbox, Is.Empty);
        Assert.That(replica.Peer(KeyA)?.Writer, Is.EqualTo("one"));
        Assert.That(replica.Value(KeyA), Is.EqualTo("\"peer\""));
        Assert.That(replica.Offline, Is.False, "nothing tried the store");
        Assert.That(((IReplicaSync)sync).Flush(), Is.Zero);
    }

    [Test]
    public async Task BothMode_AnEditTravelsOnlyOnceASendToTheStoreFailed()
    {
        var one = Replica(3);
        var two = Replica(3);
        var (s1, s2, links) = await Connect(one, two, UiSyncOptions.Default with { Mode = ReplicaSyncChoice.Both });
        try
        {
            await Task.Delay(200);
            one.Edit(KeyA, "\"waiting\"");
            await Task.Delay(300);
            Assert.That(ValueOf(two, KeyA), Is.Null, "the store can still be reached");
            one.Flush(_ => throw new TimeoutException(), 10, 100);
            await Until(() => ValueOf(two, KeyA) == "\"waiting\"");
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public void TieBreak_AnEqualRevisionLeavesTheHeldRow()
    {
        var replica = Replica(1, Row(KeyA, "\"held\"", 5, "desk"));
        Assert.That(replica.Apply(Row(KeyA, "\"other\"", 5, "laptop")), Is.Empty);
        Assert.That(replica.Value(KeyA), Is.EqualTo("\"held\""));
        replica.Apply(Row(KeyA, "\"newer\"", 6, "laptop"));
        Assert.That(replica.Value(KeyA), Is.EqualTo("\"newer\""));
    }

    [Test]
    public async Task AnotherEpochsRowsAreIgnored()
    {
        var one = Replica(2, Row(KeyA, "\"epoch-two\"", 40));
        var two = Replica(3);
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            one.Apply(Row(KeyA, "\"later\"", 41));
            await Task.Delay(500);
            Assert.That(two.Get(KeyA), Is.Null);
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task KeptCopy_ARowAnotherProcessKeptReachesThePeer_WhenTheReplicaNextKeepsItsCopy()
    {
        var store = new JsonStore(temps.New());
        var one = new MeshUiReplica(store);
        one.Apply(new MeshUiState.Batch(6, 0, 0, []));
        var two = Replica(6);
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            await Task.Delay(200);
            new MeshUiReplica(store).Apply(Row(KeyA, "\"kept\"", 9));
            Assert.That(ValueOf(one, KeyA), Is.Null, "the node hasn't read the kept copy yet");
            one.Edit(KeyB, "\"mine\"");
            Assert.That(ValueOf(one, KeyA), Is.EqualTo("\"kept\""));
            await Until(() => ValueOf(two, KeyA) == "\"kept\"");
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task Hosted_ARowOneNodeKeepsReachesTheOthersKeptCopy_AfterBothMoveToANewEpoch()
    {
        var root = MeshChannelTests.Root();
        var (selfOne, selfTwo) = (MeshChannelTests.Node(root), MeshChannelTests.Node(root));
        var (storeOne, storeTwo) = (new JsonStore(temps.New()), new JsonStore(temps.New()));
        var options = new UiSyncOptions(500, TimeSpan.FromMilliseconds(100));
        var (hostedOne, hostedTwo) = (new MeshUiReplica(storeOne), new MeshUiReplica(storeTwo));
        await using var one = new PeerConnectionManager(selfOne, PeerLinkOptions.Default);
        await using var two = new PeerConnectionManager(selfTwo, PeerLinkOptions.Default);
        using var syncOne = new PeerReplicaSync(hostedOne, options);
        using var syncTwo = new PeerReplicaSync(hostedTwo, options);
        syncOne.Attach(one);
        syncTwo.Attach(two);
        Assert.That(one.Channels.Serves(ChannelKinds.UiSync) && two.Channels.Serves(ChannelKinds.UiSync), Is.True);

        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default, selfOne, selfTwo);
        one.Adopt(dialled);
        two.Adopt(accepted);
        await Task.Delay(300);

        new MeshUiReplica(storeOne).Apply(new MeshUiState.Batch(5, 0, 12, [Row(KeyA, "\"hosted\"", 12)]));
        await Until(() => hostedOne.Epoch == 5 && hostedOne.Value(KeyA) == "\"hosted\"");
        await Task.Delay(300);
        Assert.That(hostedTwo.Get(KeyA), Is.Null, "the other node is still on its old epoch");

        new MeshUiReplica(storeTwo).Apply(new MeshUiState.Batch(5, 0, 0, []));
        await Until(() => new MeshUiReplica(storeTwo).Value(KeyA) == "\"hosted\"");
        Assert.That(hostedTwo.Epoch, Is.EqualTo(5));
    }

    [Test]
    public void TheDaemonPassesUiSyncSettingsToTheGateway()
    {
        var sync = UiSyncOptions.From(new OrchestratorSettings { MeshUiPeerBatchRows = 64, MeshUiPeerSyncMs = 250 });
        Assert.That(new GatewaySettings().Arguments(), Has.No.Member("--mesh-ui-peer-batch-rows"));
        Assert.That(new GatewaySettings { MeshUiSync = UiSyncOptions.Default }.Arguments(), Has.No.Member("--mesh-ui-peer-sync-ms"));
        var options = GatewayOptions.Parse(new GatewaySettings { MeshUiSync = sync }.Arguments(), out var error);
        Assert.That(error, Is.Empty);
        Assert.That(options!.MeshUiSync, Is.EqualTo(sync));
        var sql = UiSyncOptions.From(new OrchestratorSettings { MeshUiReplicaSync = "SQL" });
        Assert.That(GatewayOptions.Parse(new GatewaySettings { MeshUiSync = sql }.Arguments(), out _)!.MeshUiSync.Mode, Is.EqualTo(ReplicaSyncChoice.Sql));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-sync", "carrier-pigeon"], out _), Is.Null);
        Assert.That(GatewayOptions.Parse([], out _)!.MeshUiSync, Is.EqualTo(UiSyncOptions.Default));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-peer-batch-rows", "0"], out _), Is.Null);
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-peer-sync-ms", "often"], out _), Is.Null);
    }
}
