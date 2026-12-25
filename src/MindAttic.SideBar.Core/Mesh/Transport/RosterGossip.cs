using System.Buffers.Binary;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>One message of the roster exchange: a <c>hello</c> naming the channel, the mesh and the roster version held, or the
/// <c>list</c> the newer side sends. A <c>hello</c> also carries the update notices its sender holds (M.ORCH-T5007), which a node from
/// before them skips.</summary>
public sealed record RosterMessage(int V, string Type, string? Channel = null, string? MeshId = null, long Version = 0, RevocationList? List = null,
    IReadOnlyList<SignedUpdateNotice>? Updates = null);

/// <summary>
/// Carries the signed roster across peer links (M.ORCH-T3782, docs/electron/mesh-transport.md section 5). Each exchange runs on its
/// own <see cref="ChannelKinds.Roster"/> channel (M.ORCH-T3795) as length-prefixed JSON on the channel's stream: the opener says
/// <c>hello</c> with its roster version, the answerer says its own, and the side holding the newer roster sends it as a
/// <c>list</c>, which the other keeps only when <see cref="RosterStore.Offer"/> accepts it. A dialled link opens an exchange as it
/// comes up, and a newly kept roster is offered to every other link, so a revocation spreads hop by hop; links to nodes it refuses
/// close at once. The link's <see cref="ChannelRegistry"/> accepts the channel and hands it to the handler <see cref="Register"/>
/// gave it, which reads the <c>hello</c> and calls <see cref="AnswerAsync"/>; the gossip never accepts a link's streams itself.
/// <para>With <paramref name="updates"/>, both hellos also carry the signed update notices held (M.ORCH-T5007), and each side keeps the
/// ones <see cref="UpdateNotices.Offer"/> accepts. A notice only says that a version is out, so it is the one thing about a deploy that
/// reaches a kept node, whose links carry this channel and no build.</para>
/// </summary>
public sealed class RosterGossip(RosterStore store, X509Certificate2 root, Action<string>? log = null, UpdateNotices? updates = null)
{
    /// <summary>The most notices taken from one hello: there is one per core app.</summary>
    private static readonly int MaxUpdates = MeshBuildReport.CoreApps.Length;

    /// <summary>The channel name a roster hello carries, and the version of this exchange.</summary>
    public const string Channel = "roster";
    public const int Version = 1;

    /// <summary>The longest message read: a roster with a few hundred members.</summary>
    public const int MaxMessage = 4 * 1024 * 1024;

    /// <summary>A newer roster was kept; the hook for anything that must act on it (closing refused links, the daemon's mesh).</summary>
    public event Action<RosterBody>? Applied;

    /// <summary>Runs an exchange on a roster channel opened to <paramref name="link"/>'s peer through <paramref name="channels"/>;
    /// true when this node kept a newer roster from it.</summary>
    public async Task<bool> OpenAsync(ChannelRegistry channels, IPeerLink link, CancellationToken cancel = default)
    {
        await using var channel = await channels.OpenAsync(link, ChannelKinds.Roster, cancel: cancel);
        return await ExchangeAsync(channel.Stream, cancel);
    }

    /// <summary>Serves the roster channel on <paramref name="channels"/>: each one a peer opens is read for its <c>hello</c> and
    /// answered.</summary>
    public void Register(ChannelRegistry channels) => channels.Register(ChannelKinds.Roster, AnswerChannelAsync);

    /// <summary>Runs an exchange as the opener on <paramref name="stream"/>; true when this node kept a newer roster from it.</summary>
    public async Task<bool> ExchangeAsync(Stream stream, CancellationToken cancel = default)
    {
        await WriteAsync(stream, Hello(), cancel);
        return await ReadAsync(stream, cancel) is { } theirs && IsHello(theirs) && await SettleAsync(stream, theirs, cancel);
    }

    /// <summary>Answers an exchange whose <paramref name="hello"/> was already read off <paramref name="stream"/>; true when this node
    /// kept a newer roster from it.</summary>
    public async Task<bool> AnswerAsync(Stream stream, RosterMessage hello, CancellationToken cancel = default)
    {
        await WriteAsync(stream, Hello(), cancel);
        return await SettleAsync(stream, hello, cancel);
    }

    /// <summary>Whether <paramref name="message"/> opens a roster exchange this node speaks.</summary>
    public static bool IsHello(RosterMessage? message) => message is { V: Version, Type: "hello", Channel: Channel };

    /// <summary>Gossips over every link <paramref name="manager"/> holds, on its <see cref="PeerConnectionManager.Channels"/>: the
    /// roster channel is served there (<see cref="Register"/>), a link this node dialled opens an exchange as it comes up (and
    /// every link already up opens one now), and a newly kept roster closes the links it refuses and is offered to every link.</summary>
    public void Attach(PeerConnectionManager manager)
    {
        Register(manager.Channels);
        foreach (var link in manager.Links) _ = TryOpenAsync(manager.Channels, link);
        manager.LinkUp += link =>
        {
            if (link.DialledBy == manager.Self.NodeId) _ = TryOpenAsync(manager.Channels, link);
        };
        Applied += body =>
        {
            _ = manager.CloseRefusedAsync();
            foreach (var link in manager.Links) _ = TryOpenAsync(manager.Channels, link);
        };
    }

    /// <summary>Until <paramref name="cancel"/>, looks every <paramref name="every"/> whether the notices held changed, by a <c>mesh
    /// deploy</c> here or from a peer, and then opens an exchange on every link, so a new one spreads as a new roster does.</summary>
    public async Task WatchUpdatesAsync(PeerConnectionManager manager, TimeSpan every, CancellationToken cancel = default)
    {
        if (updates is null) return;
        var told = updates.Stamp;
        while (!cancel.IsCancellationRequested)
        {
            try { await Task.Delay(every, cancel); }
            catch (OperationCanceledException) { return; }
            var now = updates.Stamp;
            if (now == told) continue;
            told = now;
            foreach (var link in manager.Links) _ = TryOpenAsync(manager.Channels, link);
        }
    }

    private void TakeUpdates(RosterMessage theirs)
    {
        if (updates is null || theirs.Updates is not { Count: > 0 } offered) return;
        foreach (var notice in offered.Take(MaxUpdates).OfType<SignedUpdateNotice>())
        {
            try
            {
                if (updates.Offer(notice, DateTimeOffset.UtcNow) is not { } problem) log?.Invoke($"{notice.Read()!.App} {notice.Read()!.Version} is out, says {notice.SignedBy()}");
                else if (problem != UpdateNotices.OlderThanHeld) log?.Invoke($"update notice from a peer not kept: {problem}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"update notice from a peer not kept: {e.Message}"); }
        }
    }

    private async Task AnswerChannelAsync(PeerChannel channel, CancellationToken cancel)
    {
        try
        {
            if (await ReadAsync(channel.Stream, cancel) is { } hello && IsHello(hello)) await AnswerAsync(channel.Stream, hello, cancel);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or ObjectDisposedException)
        {
            log?.Invoke($"roster exchange with {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    private async Task TryOpenAsync(ChannelRegistry channels, IPeerLink link)
    {
        try { await OpenAsync(channels, link); }
        catch (Exception e) when (e is not OperationCanceledException) { log?.Invoke($"roster exchange with {Short(link.PeerNodeId)} failed: {e.Message}"); }
    }

    private RosterMessage Hello() => new(Version, "hello", Channel, MeshCa.MeshId(root), store.Roster?.Version ?? 0,
        Updates: updates?.Holding(DateTimeOffset.UtcNow) is { Count: > 0 } held ? held : null);

    /// <summary>The roster first, since it says who may sign a notice.</summary>
    private async Task<bool> SettleAsync(Stream stream, RosterMessage theirs, CancellationToken cancel)
    {
        if (theirs.MeshId != MeshCa.MeshId(root)) return false;
        var kept = await SettleRosterAsync(stream, theirs, cancel);
        TakeUpdates(theirs);
        return kept;
    }

    private async Task<bool> SettleRosterAsync(Stream stream, RosterMessage theirs, CancellationToken cancel)
    {
        var mine = store.Signed;
        var version = store.Roster?.Version ?? 0;
        if (mine is not null && version > theirs.Version)
        {
            await WriteAsync(stream, new RosterMessage(Version, "list", List: mine), cancel);
            return false;
        }
        if (theirs.Version <= version || await ReadAsync(stream, cancel) is not { Type: "list", List: { } list }) return false;
        if (store.Offer(list, root, DateTimeOffset.UtcNow) is { } problem)
        {
            log?.Invoke($"roster from a peer not kept: {problem}");
            return false;
        }
        if (store.Roster is { } body)
        {
            log?.Invoke($"roster version {body.Version} kept from a peer");
            Applied?.Invoke(body);
        }
        return true;
    }

    /// <summary>Writes <paramref name="message"/> as a 4-byte big-endian length and its JSON.</summary>
    public static async Task WriteAsync(Stream stream, RosterMessage message, CancellationToken cancel = default)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, RevocationList.Json);
        var frame = new byte[4 + json.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, json.Length);
        json.CopyTo(frame, 4);
        await stream.WriteAsync(frame, cancel);
        await stream.FlushAsync(cancel);
    }

    /// <summary>The next message on <paramref name="stream"/>; null at its end.</summary>
    public static async Task<RosterMessage?> ReadAsync(Stream stream, CancellationToken cancel = default)
    {
        var head = new byte[4];
        if (await stream.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, cancel) < 4) return null;
        var length = BinaryPrimitives.ReadInt32BigEndian(head);
        if (length is <= 0 or > MaxMessage) throw new InvalidDataException("a roster message's length is out of range");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancel);
        return JsonSerializer.Deserialize<RosterMessage>(body, RevocationList.Json);
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
