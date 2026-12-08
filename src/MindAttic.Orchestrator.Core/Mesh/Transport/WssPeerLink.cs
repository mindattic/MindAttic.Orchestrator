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

    private WssPeerLink(SslStream tls, bool tlsClient, string peerNodeId, string dialledBy, string path, TimeSpan handshake)
        : base(peerNodeId, dialledBy, "wss", path, handshake)
    {
        mux = new LinkMux(tls, tlsClient, this, reason => _ = CloseAsync(reason));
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
            return new WssPeerLink(tls, tlsClient, peer, tlsClient ? self.NodeId : peer, path, Stopwatch.GetElapsedTime(started.Value));
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }

    public override async ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => await mux.OpenAsync(cancel);

    public override ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => mux.AcceptAsync(cancel);

    public override async ValueTask CloseAsync(string reason)
    {
        if (!IsOpen) return;
        MarkClosed(reason);
        await mux.DisposeAsync();
    }
}

/// <summary>
/// The WebSocket carrier's streams over one TLS stream. A frame is the stream id (4 bytes, big-endian; the TLS client's are odd,
/// the server's even), its type (open, data, fin) and the payload's length (2 bytes), then the payload. Credit-based flow
/// control and channel priorities are the channel layer's (M.ORCH-T3702).
/// </summary>
internal sealed class LinkMux : IAsyncDisposable
{
    public const int HeaderSize = 7, MaxPayload = 16 * 1024;
    public const byte Open = 0, Data = 1, Fin = 2;

    private readonly SslStream tls;
    private readonly PeerLink link;
    private readonly Action<string> closed;
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly ConcurrentDictionary<uint, MuxStream> streams = new();
    private readonly Channel<MuxStream> accepted = Channel.CreateUnbounded<MuxStream>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly CancellationTokenSource stop = new();
    private uint nextId;

    public LinkMux(SslStream tls, bool tlsClient, PeerLink link, Action<string> closed)
    {
        this.tls = tls;
        this.link = link;
        this.closed = closed;
        nextId = tlsClient ? 1u : 2u;
    }

    public void Start() => _ = ReadLoopAsync();

    public async ValueTask<MuxStream> OpenAsync(CancellationToken cancel)
    {
        var id = Interlocked.Add(ref nextId, 2) - 2;
        var stream = new MuxStream(this, id);
        streams[id] = stream;
        await SendAsync(id, Open, ReadOnlyMemory<byte>.Empty, cancel);
        return stream;
    }

    public async ValueTask<Stream> AcceptAsync(CancellationToken cancel) => await accepted.Reader.ReadAsync(cancel);

    public async ValueTask SendAsync(uint id, byte type, ReadOnlyMemory<byte> payload, CancellationToken cancel)
    {
        var frame = ArrayPool<byte>.Shared.Rent(HeaderSize + payload.Length);
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(frame, id);
            frame[4] = type;
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(5), (ushort)payload.Length);
            payload.Span.CopyTo(frame.AsSpan(HeaderSize));
            await writing.WaitAsync(cancel);
            try
            {
                await tls.WriteAsync(frame.AsMemory(0, HeaderSize + payload.Length), cancel);
                await tls.FlushAsync(cancel);
            }
            finally { writing.Release(); }
            link.CountSent(payload.Length);
        }
        finally { ArrayPool<byte>.Shared.Return(frame); }
    }

    public void Forget(uint id) => streams.TryRemove(id, out _);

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
                if (payload.Length > 0 && !await ReadFullAsync(payload)) break;
                link.CountReceived(payload.Length);
                switch (type)
                {
                    case Open:
                        var stream = new MuxStream(this, id);
                        if (streams.TryAdd(id, stream)) accepted.Writer.TryWrite(stream);
                        break;
                    case Data:
                        if (streams.TryGetValue(id, out var target)) target.Deliver(payload);
                        break;
                    case Fin:
                        if (streams.TryGetValue(id, out var ended)) ended.EndOfInput();
                        break;
                    default:
                        throw new InvalidDataException($"unknown mux frame type {type}");
                }
            }
        }
        catch (OperationCanceledException) { reason = "closed"; }
        catch (Exception e) { reason = e is IOException or ObjectDisposedException ? "closed" : e.Message; }
        accepted.Writer.TryComplete();
        foreach (var stream in streams.Values) stream.EndOfInput();
        closed(reason);
    }

    private async Task<bool> ReadFullAsync(byte[] buffer)
    {
        var read = await tls.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop.Token);
        return read == buffer.Length;
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        await tls.DisposeAsync();
    }
}

/// <summary>One stream of a <see cref="LinkMux"/>: reads what the peer sent on it until its fin, writes data frames of at most
/// <see cref="LinkMux.MaxPayload"/>, sends a fin when disposed.</summary>
internal sealed class MuxStream(LinkMux mux, uint id) : Stream
{
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleWriter = true, SingleReader = true });
    private byte[]? current;
    private int offset;
    private int finished;

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    internal void Deliver(byte[] payload) => incoming.Writer.TryWrite(payload);
    internal void EndOfInput() => incoming.Writer.TryComplete();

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
        return count;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
    {
        if (Volatile.Read(ref finished) != 0) throw new ObjectDisposedException(nameof(MuxStream));
        for (var at = 0; at < buffer.Length; at += LinkMux.MaxPayload)
            await mux.SendAsync(id, LinkMux.Data, buffer.Slice(at, Math.Min(LinkMux.MaxPayload, buffer.Length - at)), cancel);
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
        try { await mux.SendAsync(id, LinkMux.Fin, ReadOnlyMemory<byte>.Empty, CancellationToken.None); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        await base.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Volatile.Read(ref finished) == 0) _ = DisposeAsync().AsTask();
        base.Dispose(disposing);
    }
}
