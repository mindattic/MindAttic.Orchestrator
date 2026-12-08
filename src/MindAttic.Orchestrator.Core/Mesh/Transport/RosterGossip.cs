using System.Buffers.Binary;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>One message of the roster exchange: a <c>hello</c> naming the channel, the mesh and the roster version held, or the
/// <c>list</c> the newer side sends.</summary>
public sealed record RosterMessage(int V, string Type, string? Channel = null, string? MeshId = null, long Version = 0, RevocationList? List = null);

/// <summary>
/// Carries the signed roster across peer links (M.ORCH-T3782, docs/electron/mesh-transport.md section 5). Each exchange runs on its
/// own link stream as length-prefixed JSON: the opener says <c>hello</c> with its roster version, the answerer says its own, and the
/// side holding the newer roster sends it as a <c>list</c>, which the other keeps only when <see cref="RosterStore.Offer"/> accepts
/// it. A dialled link opens an exchange as it comes up, and a newly kept roster is offered to every other link, so a revocation
/// spreads hop by hop; links to nodes it refuses close at once. <see cref="AnswerAsync"/> is what a stream whose first message is
/// a roster <c>hello</c> is handed to, by <see cref="ServeAsync"/> or by whatever else reads a link's streams.
/// </summary>
public sealed class RosterGossip(RosterStore store, X509Certificate2 root, Action<string>? log = null)
{
    /// <summary>The channel name a roster hello carries, and the version of this exchange.</summary>
    public const string Channel = "roster";
    public const int Version = 1;

    /// <summary>The longest message read: a roster with a few hundred members.</summary>
    public const int MaxMessage = 4 * 1024 * 1024;

    /// <summary>A newer roster was kept; the hook for anything that must act on it (closing refused links, the daemon's mesh).</summary>
    public event Action<RosterBody>? Applied;

    /// <summary>Runs an exchange on a new stream of <paramref name="link"/>; true when this node kept a newer roster from it.</summary>
    public async Task<bool> OpenAsync(IPeerLink link, CancellationToken cancel = default)
    {
        await using var stream = await link.OpenStreamAsync(cancel);
        return await ExchangeAsync(stream, cancel);
    }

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

    /// <summary>Gossips over every link <paramref name="manager"/> holds: a link this node dialled opens an exchange as it comes up
    /// (and every link already up opens one now), every link's streams are answered (<see cref="ServeAsync"/>), and a newly kept
    /// roster closes the links it refuses and is offered to every link.</summary>
    public void Attach(PeerConnectionManager manager)
    {
        foreach (var link in manager.Links)
        {
            _ = ServeAsync(link);
            _ = TryOpenAsync(link);
        }
        manager.LinkUp += link =>
        {
            _ = ServeAsync(link);
            if (link.DialledBy == manager.Self.NodeId) _ = TryOpenAsync(link);
        };
        Applied += body =>
        {
            _ = manager.CloseRefusedAsync();
            foreach (var link in manager.Links) _ = TryOpenAsync(link);
        };
    }

    /// <summary>Answers each roster exchange <paramref name="link"/>'s peer opens until the link closes; other streams are closed.</summary>
    public async Task ServeAsync(IPeerLink link, CancellationToken cancel = default)
    {
        while (link.IsOpen && !cancel.IsCancellationRequested)
        {
            Stream stream;
            try { stream = await link.AcceptStreamAsync(cancel); }
            catch (Exception) { return; }
            _ = AnswerStreamAsync(stream, link.PeerNodeId, cancel);
        }
    }

    private async Task AnswerStreamAsync(Stream stream, string peer, CancellationToken cancel)
    {
        await using (stream)
        {
            try
            {
                if (await ReadAsync(stream, cancel) is { } hello && IsHello(hello)) await AnswerAsync(stream, hello, cancel);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or ObjectDisposedException)
            {
                log?.Invoke($"roster exchange with {Short(peer)} failed: {e.Message}");
            }
        }
    }

    private async Task TryOpenAsync(IPeerLink link)
    {
        try { await OpenAsync(link); }
        catch (Exception e) when (e is not OperationCanceledException) { log?.Invoke($"roster exchange with {Short(link.PeerNodeId)} failed: {e.Message}"); }
    }

    private RosterMessage Hello() => new(Version, "hello", Channel, MeshCa.MeshId(root), store.Roster?.Version ?? 0);

    private async Task<bool> SettleAsync(Stream stream, RosterMessage theirs, CancellationToken cancel)
    {
        var mine = store.Signed;
        var version = store.Roster?.Version ?? 0;
        if (theirs.MeshId != MeshCa.MeshId(root)) return false;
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
