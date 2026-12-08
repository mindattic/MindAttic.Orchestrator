using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Security;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// A peer link inside a WebSocket (M.ORCH-T3700, docs/electron/mesh-transport.md section 8), for networks that block UDP: to the
/// peer's Gateway at <c>/mesh/link</c>, or through the relay. Inside the carrier, <see cref="SslStream"/> runs TLS 1.3 with the
/// mesh certificates both ways and ALPN <see cref="RelayClient.Alpn"/>, checked by the mesh's <see cref="PeerValidator"/>
/// (revocation included); the carrier's own TLS authenticates nothing. Streams are multiplexed over the one TLS stream by
/// <see cref="LinkMux"/>, so callers see the same streams as on <see cref="QuicPeerLink"/>.
/// </summary>
public sealed class WssPeerLink : PeerLink
{
    private readonly LinkMux mux;

    private WssPeerLink(SslStream tls, bool tlsClient, string peerNodeId, string dialledBy, string path, TimeSpan handshake, int window)
        : base(peerNodeId, dialledBy, "wss", path, handshake)
    {
        mux = new LinkMux(tls, tlsClient, window, this, reason => _ = CloseAsync(reason));
        mux.Start();
    }

    /// <summary>The <c>/mesh/link</c> address on the peer's Gateway at <paramref name="gateway"/> (its https or wss base).</summary>
    public static Uri LinkUri(Uri gateway) => new UriBuilder(new Uri(gateway, "mesh/link"))
    {
        Scheme = gateway.Scheme is "https" or "wss" ? "wss" : "ws",
    }.Uri;

    /// <summary>Dials <paramref name="peerNodeId"/> through its Gateway at <paramref name="gateway"/>; the dialler is the inner TLS
    /// client and the peer must prove it is that node.</summary>
    public static async Task<WssPeerLink> DialAsync(Uri gateway, string peerNodeId, string path, PeerLinkSecurity self, PeerLinkOptions options, CancellationToken cancel = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(options.Handshake);
        var started = Stopwatch.GetTimestamp();
        // The Gateway's own certificate only carries the link; the mesh certificates inside decide who the peer is.
        var handler = new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } };
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = options.KeepAlive;
        socket.Options.KeepAliveTimeout = options.IdleTimeout;
        try
        {
            using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
            await socket.ConnectAsync(LinkUri(gateway), invoker, timeout.Token);
        }
        catch
        {
            socket.Dispose();
            handler.Dispose();
            throw;
        }
        return await OverAsync(WebSocketStream.Create(socket, WebSocketMessageType.Binary, ownsWebSocket: true), true, peerNodeId, path, self, options, cancel, started);
    }

    /// <summary>Answers a peer that dialled this node's <c>/mesh/link</c>: this side is the TLS server and learns the peer from the
    /// certificate it proves.</summary>
    public static Task<WssPeerLink> AcceptAsync(Stream carrier, string path, PeerLinkSecurity self, PeerLinkOptions options, CancellationToken cancel = default) =>
        OverAsync(carrier, false, null, path, self, options, cancel);

    /// <summary>Runs the link over <paramref name="carrier"/> (a WebSocket stream, or a relay's spliced stream where the lower
    /// NodeId is the TLS client, <see cref="RelayClient.IsTlsClient"/>). The link owns <paramref name="carrier"/>.</summary>
    public static async Task<WssPeerLink> OverAsync(Stream carrier, bool tlsClient, string? peerNodeId, string path, PeerLinkSecurity self, PeerLinkOptions options,
        CancellationToken cancel = default, long? started = null)
    {
        started ??= Stopwatch.GetTimestamp();
        if (tlsClient && peerNodeId is null) throw new ArgumentNullException(nameof(peerNodeId), "the TLS client must name the peer it dials");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(options.Handshake);
        var tls = new SslStream(carrier, leaveInnerStreamOpen: false);
        try
        {
            if (tlsClient) await tls.AuthenticateAsClientAsync(MeshTls.Client(self, peerNodeId!), timeout.Token);
            else await tls.AuthenticateAsServerAsync(MeshTls.Server(self), timeout.Token);
            var peer = MeshTls.PeerOf(tls.RemoteCertificate);
            return new WssPeerLink(tls, tlsClient, peer, tlsClient ? self.NodeId : peer, path, Stopwatch.GetElapsedTime(started.Value), options.ChannelWindow);
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }

    public override ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => ValueTask.FromResult<Stream>(mux.OpenStream());

    public override ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => mux.AcceptAsync(cancel);

    public override async ValueTask CloseAsync(string reason)
    {
        if (!IsOpen) return;
        MarkClosed(reason);
        await mux.DisposeAsync();
    }
}

/// <summary>
/// The WebSocket carrier's streams over one TLS stream (M.ORCH-T3700, M.ORCH-T3702). A frame is the stream id (4 bytes,
/// big-endian; the TLS client's are odd, the server's even), its type, the payload's length (2 bytes) and the payload: open
/// (the opener's credit window, 4 bytes), data (at most <see cref="MaxPayload"/>), fin (the sender is done with the stream) or
/// credit (4 bytes more the receiver may be sent). Each side may send a stream no more than the credit its reader granted, which
/// starts at the reader's window and grows as the reader consumes, so a slow reader only stops its own stream and the read loop
/// never waits on one; a peer that sends past its credit is a protocol error that closes the link. One writer sends the queued
/// frames: open and credit frames first, then data and fin frames by their stream's <see cref="ChannelPriority"/>, so rpc and
/// ui-sync go before bulk.
/// </summary>
internal sealed class LinkMux : IAsyncDisposable
{
    public const int HeaderSize = 7, MaxPayload = 16 * 1024, CreditSize = 4;
    public const byte Open = 0, Data = 1, Fin = 2, Credit = 3;
    private const int ControlQueue = 0;

    private readonly SslStream tls;
    private readonly PeerLink link;
    private readonly Action<string> closed;
    private readonly ConcurrentQueue<Frame>[] queues;
    private readonly SemaphoreSlim queued = new(0);
    private readonly ConcurrentDictionary<uint, MuxStream> streams = new();
    private readonly Channel<MuxStream> accepted = Channel.CreateUnbounded<MuxStream>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly CancellationTokenSource stop = new();
    private uint nextId;
    private int down;

    private readonly record struct Frame(byte[] Bytes, int Length);

    public LinkMux(SslStream tls, bool tlsClient, int window, PeerLink link, Action<string> closed)
    {
        this.tls = tls;
        this.link = link;
        this.closed = closed;
        Window = window;
        nextId = tlsClient ? 1u : 2u;
        queues = new ConcurrentQueue<Frame>[1 + Enum.GetValues<ChannelPriority>().Length];
        for (var i = 0; i < queues.Length; i++) queues[i] = new ConcurrentQueue<Frame>();
    }

    /// <summary>The credit this side grants each stream's sender before the reader consumes anything.</summary>
    public int Window { get; }

    public void Start()
    {
        _ = ReadLoopAsync();
        _ = WriteLoopAsync();
    }

    public MuxStream OpenStream()
    {
        if (Volatile.Read(ref down) != 0) throw new IOException("the link is closed");
        var id = Interlocked.Add(ref nextId, 2) - 2;
        var stream = new MuxStream(this, id, sendCredit: 0);
        streams[id] = stream;
        Span<byte> window = stackalloc byte[CreditSize];
        BinaryPrimitives.WriteUInt32BigEndian(window, (uint)Window);
        if (!Enqueue(id, Open, window, ControlQueue)) throw new IOException("the link is closed");
        return stream;
    }

    public async ValueTask<Stream> AcceptAsync(CancellationToken cancel) => await accepted.Reader.ReadAsync(cancel);

    /// <summary>Queues a frame for the writer at <paramref name="queue"/> (0 for open and credit, 1 + priority otherwise); false
    /// once the link is down.</summary>
    public bool Enqueue(uint id, byte type, ReadOnlySpan<byte> payload, int queue)
    {
        if (Volatile.Read(ref down) != 0) return false;
        var bytes = ArrayPool<byte>.Shared.Rent(HeaderSize + payload.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        bytes[4] = type;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(5), (ushort)payload.Length);
        payload.CopyTo(bytes.AsSpan(HeaderSize));
        queues[queue].Enqueue(new Frame(bytes, HeaderSize + payload.Length));
        queued.Release();
        return true;
    }

    public static int QueueOf(ChannelPriority priority) => 1 + (int)priority;

    public void GrantCredit(uint id, int bytes)
    {
        Span<byte> credit = stackalloc byte[CreditSize];
        BinaryPrimitives.WriteUInt32BigEndian(credit, (uint)bytes);
        Enqueue(id, Credit, credit, ControlQueue);
    }

    public void Forget(uint id) => streams.TryRemove(id, out _);

    private async Task WriteLoopAsync()
    {
        try
        {
            while (true)
            {
                await queued.WaitAsync(stop.Token);
                Frame frame = default;
                foreach (var queue in queues)
                    if (queue.TryDequeue(out frame)) break;
                try { await tls.WriteAsync(frame.Bytes.AsMemory(0, frame.Length), stop.Token); }
                finally { ArrayPool<byte>.Shared.Return(frame.Bytes); }
                link.CountSent(frame.Length - HeaderSize);
                if (queued.CurrentCount == 0) await tls.FlushAsync(stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Shutdown(e is IOException or ObjectDisposedException ? "closed" : e.Message); }
    }

    private async Task ReadLoopAsync()
    {
        var header = new byte[HeaderSize];
        var reason = "closed by the peer";
        try
        {
            while (true)
            {
                if (!await ReadFullAsync(header)) break;
                var id = BinaryPrimitives.ReadUInt32BigEndian(header);
                var type = header[4];
                var payload = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(5))];
                if (payload.Length > MaxPayload) throw new InvalidDataException($"a mux frame of {payload.Length} bytes is over the {MaxPayload}-byte limit");
                if (payload.Length > 0 && !await ReadFullAsync(payload)) break;
                link.CountReceived(payload.Length);
                switch (type)
                {
                    case Open:
                        var stream = new MuxStream(this, id, sendCredit: CreditOf(payload));
                        if (!streams.TryAdd(id, stream)) throw new InvalidDataException($"the peer opened stream {id} twice");
                        GrantCredit(id, Window);
                        accepted.Writer.TryWrite(stream);
                        break;
                    case Data:
                        if (streams.TryGetValue(id, out var target) && !target.Deliver(payload))
                            throw new InvalidDataException($"the peer sent stream {id} more than its credit");
                        break;
                    case Fin:
                        if (streams.TryGetValue(id, out var ended)) ended.PeerFinished();
                        break;
                    case Credit:
                        if (streams.TryGetValue(id, out var credited)) credited.AddCredit(CreditOf(payload));
                        break;
                    default:
                        throw new InvalidDataException($"unknown mux frame type {type}");
                }
            }
        }
        catch (OperationCanceledException) { reason = "closed"; }
        catch (Exception e) { reason = e is IOException or ObjectDisposedException ? "closed" : e.Message; }
        Shutdown(reason);
    }

    private static uint CreditOf(byte[] payload) =>
        payload.Length == CreditSize ? BinaryPrimitives.ReadUInt32BigEndian(payload) : throw new InvalidDataException("a credit of the wrong size");

    private async Task<bool> ReadFullAsync(byte[] buffer)
    {
        var read = await tls.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop.Token);
        return read == buffer.Length;
    }

    /// <summary>Stops both loops and ends every stream; with a reason, tells the link why.</summary>
    private void Shutdown(string? reason)
    {
        if (Interlocked.Exchange(ref down, 1) != 0) return;
        stop.Cancel();
        accepted.Writer.TryComplete();
        foreach (var stream in streams.Values) stream.LinkDown();
        if (reason is not null) closed(reason);
    }

    public async ValueTask DisposeAsync()
    {
        Shutdown(null);
        await tls.DisposeAsync();
    }
}

/// <summary>One stream of a <see cref="LinkMux"/>: reads what the peer sent on it until its fin, granting the peer credit back as
/// it reads; writes data frames of at most <see cref="LinkMux.MaxPayload"/>, each waiting for credit the peer granted; sends a
/// fin when disposed. Its <see cref="Priority"/> places its frames among the other streams'.</summary>
internal sealed class MuxStream : Stream, IPrioritizedStream
{
    private readonly LinkMux mux;
    private readonly uint id;
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleWriter = true, SingleReader = true });
    private readonly object gate = new();
    private byte[]? current;
    private int offset;
    private int finished;
    private long sendCredit, received, granted;
    private int consumed;
    private TaskCompletionSource? creditArrived;
    private string? ended;

    internal MuxStream(LinkMux mux, uint id, long sendCredit)
    {
        this.mux = mux;
        this.id = id;
        this.sendCredit = sendCredit;
        granted = mux.Window;
    }

    public ChannelPriority Priority { get; set; } = ChannelPriority.Normal;

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>Buffers what the peer sent; false when it is past the credit this side granted.</summary>
    internal bool Deliver(byte[] payload)
    {
        lock (gate)
        {
            received += payload.Length;
            if (received > granted) return false;
        }
        incoming.Writer.TryWrite(payload);
        return true;
    }

    internal void AddCredit(uint bytes)
    {
        TaskCompletionSource? waiter;
        lock (gate)
        {
            sendCredit += bytes;
            waiter = creditArrived;
            creditArrived = null;
        }
        waiter?.TrySetResult();
    }

    internal void PeerFinished() => End("the peer closed the stream");

    internal void LinkDown() => End("the link is closed");

    private void End(string reason)
    {
        incoming.Writer.TryComplete();
        TaskCompletionSource? waiter;
        lock (gate)
        {
            ended ??= reason;
            waiter = creditArrived;
            creditArrived = null;
        }
        waiter?.TrySetResult();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        while (current is null || offset == current.Length)
        {
            if (!await incoming.Reader.WaitToReadAsync(cancel)) return 0;
            if (incoming.Reader.TryRead(out current)) offset = 0;
        }
        var count = Math.Min(buffer.Length, current.Length - offset);
        current.AsMemory(offset, count).CopyTo(buffer);
        offset += count;
        Consumed(count);
        return count;
    }

    /// <summary>Grants the peer back what was read once it adds up to half the window.</summary>
    private void Consumed(int count)
    {
        var grant = 0;
        lock (gate)
        {
            consumed += count;
            if (ended is null && consumed >= mux.Window / 2)
            {
                grant = consumed;
                granted += grant;
                consumed = 0;
            }
        }
        if (grant > 0) mux.GrantCredit(id, grant);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
    {
        if (Volatile.Read(ref finished) != 0) throw new ObjectDisposedException(nameof(MuxStream));
        for (var at = 0; at < buffer.Length;)
        {
            var take = await TakeCreditAsync(Math.Min(LinkMux.MaxPayload, buffer.Length - at), cancel);
            if (!mux.Enqueue(id, LinkMux.Data, buffer.Span.Slice(at, take), LinkMux.QueueOf(Priority))) throw new IOException("the link is closed");
            at += take;
        }
    }

    private async ValueTask<int> TakeCreditAsync(int want, CancellationToken cancel)
    {
        while (true)
        {
            Task arrived;
            lock (gate)
            {
                if (ended is not null) throw new IOException(ended);
                if (sendCredit > 0)
                {
                    var take = (int)Math.Min(want, sendCredit);
                    sendCredit -= take;
                    return take;
                }
                creditArrived ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                arrived = creditArrived.Task;
            }
            await arrived.WaitAsync(cancel);
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancel) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        mux.Forget(id);
        mux.Enqueue(id, LinkMux.Fin, ReadOnlySpan<byte>.Empty, LinkMux.QueueOf(Priority));
        End("the stream is closed");
        await base.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Volatile.Read(ref finished) == 0) _ = DisposeAsync().AsTask();
        base.Dispose(disposing);
    }
}
