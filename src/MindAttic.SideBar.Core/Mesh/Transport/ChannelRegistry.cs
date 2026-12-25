using System.Collections.Concurrent;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// One open channel on a peer link (M.ORCH-T3702): its kind, the metadata it was opened with, the peer's NodeId (authenticated by
/// the link) and its messages, framed by <see cref="ChannelFraming"/>. Sends may come from several callers at once; receives
/// from one reader. Disposing it ends the stream, which the peer reads as the channel's end.
/// </summary>
public sealed class PeerChannel : IAsyncDisposable
{
    private readonly SemaphoreSlim sending = new(1, 1);
    private readonly int maxMessage;
    private readonly Flow.FlowCounter? flow;
    private int disposed;

    internal PeerChannel(ChannelKind kind, IReadOnlyDictionary<string, string> meta, string peerNodeId, Stream stream, int maxMessage, Flow.FlowCounter? flow = null)
    {
        this.flow = flow;
        Kind = kind;
        Meta = meta;
        PeerNodeId = peerNodeId;
        Stream = stream;
        this.maxMessage = maxMessage;
    }

    public ChannelKind Kind { get; }
    public IReadOnlyDictionary<string, string> Meta { get; }
    public string PeerNodeId { get; }

    /// <summary>The largest message the channel carries.</summary>
    public int MaxMessage => maxMessage;

    /// <summary>The channel's stream, for a kind that carries raw bytes (db-tunnel) after the open and answer.</summary>
    public Stream Stream { get; }

    /// <summary>Counts bytes a raw-byte kind wrote to <see cref="Stream"/> on the channel's flow counter (M.ORCH-T4510).</summary>
    internal void CountSent(int bytes) => flow?.Sent(bytes);

    /// <summary>Counts bytes a raw-byte kind read from <see cref="Stream"/> on the channel's flow counter (M.ORCH-T4510).</summary>
    internal void CountReceived(int bytes) => flow?.Received(bytes);

    public async ValueTask SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancel = default)
    {
        await sending.WaitAsync(cancel);
        try { await ChannelFraming.WriteAsync(Stream, message, maxMessage, cancel); }
        finally { sending.Release(); }
        flow?.Sent(message.Length);
    }

    /// <summary>The next message, or null once the peer ended the channel.</summary>
    public ValueTask<byte[]?> ReceiveAsync(CancellationToken cancel = default) =>
        flow is null ? ChannelFraming.ReadAsync(Stream, maxMessage, cancel) : ReceiveCountedAsync(flow, cancel);

    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<byte[]?> ReceiveCountedAsync(Flow.FlowCounter counter, CancellationToken cancel)
    {
        var message = await ChannelFraming.ReadAsync(Stream, maxMessage, cancel);
        if (message is not null) counter.Received(message.Length);
        return message;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { await Stream.DisposeAsync(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Quic.QuicException) { }
    }
}

/// <summary>
/// The channels a node serves and opens on its peer links (M.ORCH-T3702, docs/electron/mesh-transport.md section 9). A handler is
/// registered per <see cref="ChannelKind"/> with who may open it (every member by default; deploy only issuers, db-tunnel only
/// on the rendezvous node, as the caller decides from the roster). <see cref="ServeAsync"/> takes every stream a peer opens,
/// reads its <see cref="ChannelOpen"/> within <see cref="ChannelOptions.OpenTimeout"/> and accepts it, or refuses it with a reason:
/// a kind this build doesn't know or doesn't serve, a peer not allowed it, a second rpc or ui-sync on the link, or more than
/// <see cref="ChannelOptions.MaxPerLink"/> open at once. Each channel's stream sends at its kind's priority, and per-stream
/// flow control (QUIC's own, or <see cref="LinkMux"/>'s credit window) keeps a slow reader from holding up the others.
/// With a <see cref="Flow.MeshFlow"/> each channel counts its messages on its peer and kind's counter, taken when it opens
/// (M.ORCH-T3931); a refused open counts as that counter's error.
/// </summary>
public sealed class ChannelRegistry(ChannelOptions options, Flow.MeshFlow? flow = null)
{
    private sealed record Handler(ChannelKind Kind, Func<PeerChannel, CancellationToken, Task> Run, Func<string, bool> Allowed);

    private sealed class LinkState
    {
        public int Open;
        public readonly HashSet<string> Singles = [];
    }

    private readonly ConcurrentDictionary<string, Handler> handlers = new();

    public ChannelOptions Options { get; } = options;

    /// <summary>Whether a peer's link is one to or from a kept node (M.ORCH-T5002): its scope is <c>member-node</c>, and it carries only
    /// what <see cref="MemberNodeScope"/> lists, whichever end opens the channel (M.ORCH-T5004).</summary>
    public Func<string, bool> Limited { get; set; } = _ => false;

    /// <summary>Whether a peer's certificate names a keeper the roster doesn't name for it (M.ORCH-T5004), as before the roster with its
    /// join arrives: nobody can say whose it is yet, so no CLI is shown to it.</summary>
    public Func<string, bool> KeeperUnsettled { get; set; } = _ => false;

    /// <summary>Serves <paramref name="kind"/> with <paramref name="handler"/>, replacing any handler it had. The channel is
    /// disposed when the handler returns.</summary>
    public void Register(ChannelKind kind, Func<PeerChannel, CancellationToken, Task> handler, Func<string, bool>? allowed = null) =>
        handlers[kind.Name] = new Handler(kind, handler, allowed ?? (_ => true));

    public bool Unregister(ChannelKind kind) => handlers.TryRemove(kind.Name, out _);

    public bool Serves(ChannelKind kind) => handlers.ContainsKey(kind.Name);

    /// <summary>Opens a <paramref name="kind"/> channel to the link's peer; throws <see cref="ChannelRefusedException"/> when the
    /// peer refuses it or doesn't answer within <see cref="ChannelOptions.OpenTimeout"/>, and at once for a kind a kept node's link
    /// doesn't carry.</summary>
    public async Task<PeerChannel> OpenAsync(IPeerLink link, ChannelKind kind, IReadOnlyDictionary<string, string>? meta = null, CancellationToken cancel = default)
    {
        if (!MemberNodeScope.AllowsChannel(kind) && Limited(link.PeerNodeId)) throw new ChannelRefusedException(kind.Name, NotOnAKeptLink(kind));
        meta ??= new Dictionary<string, string>();
        var counter = flow?.ChannelTo(link.PeerNodeId, kind.Name);
        var stream = await link.OpenStreamAsync(cancel);
        if (stream is IPrioritizedStream prioritized) prioritized.Priority = kind.Priority;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(Options.OpenTimeout);
        ChannelAnswer answer;
        try
        {
            await ChannelFraming.WriteJsonAsync(stream, new ChannelOpen(kind.Name, meta), Options.MaxMessage, timeout.Token);
            answer = await ChannelFraming.ReadJsonAsync<ChannelAnswer>(stream, Options.MaxMessage, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            await stream.DisposeAsync();
            counter?.Failed();
            throw new ChannelRefusedException(kind.Name, $"no answer within {Options.OpenTimeout.TotalSeconds:0} s");
        }
        catch (EndOfStreamException)
        {
            await stream.DisposeAsync();
            counter?.Failed();
            throw new ChannelRefusedException(kind.Name, "the peer closed it");
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
        if (!answer.Ok)
        {
            await stream.DisposeAsync();
            counter?.Failed();
            throw new ChannelRefusedException(kind.Name, answer.Reason ?? "refused");
        }
        return new PeerChannel(kind, meta, link.PeerNodeId, stream, Options.MaxMessage, counter);
    }

    /// <summary>Accepts the channels the link's peer opens and runs each one's handler, until the link closes or
    /// <paramref name="cancel"/> fires, or at once on a link that takes no streams (its accept throws
    /// <see cref="NotSupportedException"/>, M.ORCH-T3796). Handlers already running go on until their channels end.</summary>
    public async Task ServeAsync(IPeerLink link, CancellationToken cancel = default)
    {
        var state = new LinkState();
        while (true)
        {
            Stream stream;
            try { stream = await link.AcceptStreamAsync(cancel); }
            catch (Exception e) when (e is OperationCanceledException or System.Threading.Channels.ChannelClosedException or ObjectDisposedException or IOException
                or System.Net.Quic.QuicException or NotSupportedException) { return; }
            _ = AcceptOneAsync(link, stream, state, cancel);
        }
    }

    private async Task AcceptOneAsync(IPeerLink link, Stream stream, LinkState state, CancellationToken cancel)
    {
        Handler? handler = null;
        PeerChannel? channel = null;
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timeout.CancelAfter(Options.OpenTimeout);
                var open = await ChannelFraming.ReadJsonAsync<ChannelOpen>(stream, Options.MaxMessage, timeout.Token);
                var refusal = Admit(link.PeerNodeId, open.Kind, state, out handler);
                if (handler is not null && stream is IPrioritizedStream prioritized) prioritized.Priority = handler.Kind.Priority;
                await ChannelFraming.WriteJsonAsync(stream, new ChannelAnswer(refusal is null, refusal), Options.MaxMessage, timeout.Token);
                if (refusal is not null)
                {
                    handler = null;
                    return;
                }
                channel = new PeerChannel(handler!.Kind, open.Meta ?? new Dictionary<string, string>(), link.PeerNodeId, stream, Options.MaxMessage,
                    flow?.ChannelTo(link.PeerNodeId, handler.Kind.Name));
            }
            await handler.Run(channel, cancel);
        }
        catch (Exception) { }
        finally
        {
            if (handler is not null) Release(handler.Kind, state);
            if (channel is not null) await channel.DisposeAsync();
            else
            {
                try { await stream.DisposeAsync(); }
                catch (Exception) { }
            }
        }
    }

    /// <summary>Takes a slot for a <paramref name="name"/> channel from <paramref name="peer"/>, or says why not.</summary>
    private string? Admit(string peer, string name, LinkState state, out Handler? handler)
    {
        handler = null;
        var kind = ChannelKinds.Find(name);
        if (kind is null) return $"unknown channel kind '{name}'";
        if (!handlers.TryGetValue(kind.Name, out var found)) return $"this node doesn't serve {kind.Name}";
        if (!MemberNodeScope.AllowsChannel(kind) && Limited(peer)) return NotOnAKeptLink(kind);
        if (!found.Allowed(peer)) return $"this node is not allowed {kind.Name}";
        lock (state)
        {
            if (state.Open >= Options.MaxPerLink) return $"{Options.MaxPerLink} channels are already open on this link";
            if (kind.OnePerLink && !state.Singles.Add(kind.Name)) return $"a {kind.Name} channel is already open on this link";
            state.Open++;
        }
        handler = found;
        return null;
    }

    private static string NotOnAKeptLink(ChannelKind kind) => $"{kind.Name} isn't open between a member's own machine and another";

    private static void Release(ChannelKind kind, LinkState state)
    {
        lock (state)
        {
            state.Open--;
            if (kind.OnePerLink) state.Singles.Remove(kind.Name);
        }
    }
}
