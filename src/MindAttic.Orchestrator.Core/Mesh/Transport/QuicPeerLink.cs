using System.Diagnostics;
using System.Net;
using System.Net.Quic;
using System.Runtime.Versioning;
using System.Threading.Channels;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>The OS check the QUIC types need: System.Net.Quic exists on Linux, macOS and Windows only.</summary>
public static class QuicPlatform
{
    [SupportedOSPlatformGuard("linux"), SupportedOSPlatformGuard("macos"), SupportedOSPlatformGuard("windows")]
    public static bool Available => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();
}

/// <summary>
/// A peer link over QUIC (M.ORCH-T3700, docs/electron/mesh-transport.md section 8): <c>System.Net.Quic</c> over MsQuic, TLS 1.3
/// with ALPN <see cref="RelayClient.Alpn"/>, both certificates required and checked by the mesh's <see cref="PeerValidator"/>
/// (revocation included) at every handshake, no 0-RTT, the idle timeout and keep-alive from <see cref="PeerLinkOptions"/>. Each
/// stream is a QUIC bidirectional stream.
/// </summary>
[SupportedOSPlatform("linux"), SupportedOSPlatform("macos"), SupportedOSPlatform("windows")]
public sealed class QuicPeerLink : PeerLink
{
    internal const long ClosedCode = 0, StreamAbortedCode = 1;

    private readonly QuicConnection connection;
    private readonly Channel<QuicStream> inbound = Channel.CreateUnbounded<QuicStream>(new UnboundedChannelOptions { SingleWriter = true });

    private QuicPeerLink(QuicConnection connection, string peerNodeId, string dialledBy, string path, TimeSpan handshake)
        : base(peerNodeId, dialledBy, "quic", path, handshake)
    {
        this.connection = connection;
        _ = AcceptLoopAsync();
    }

    /// <summary>Whether this machine can run QUIC (MsQuic present); when not, links use <see cref="WssPeerLink"/>.</summary>
    public static bool IsSupported => QuicConnection.IsSupported && QuicListener.IsSupported;

    public override IPEndPoint Remote => connection.RemoteEndPoint;

    /// <summary>Dials <paramref name="peerNodeId"/> at <paramref name="endPoint"/> over <paramref name="path"/>; the peer must prove
    /// it is that node. <paramref name="local"/> is the local port to dial from (a punched one, <see cref="HolePunch"/>).</summary>
    public static async Task<QuicPeerLink> DialAsync(IPEndPoint endPoint, string peerNodeId, string path, PeerLinkSecurity self, PeerLinkOptions options, CancellationToken cancel = default,
        IPEndPoint? local = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(options.Handshake);
        var started = Stopwatch.GetTimestamp();
        var connection = await QuicConnection.ConnectAsync(new QuicClientConnectionOptions
        {
            RemoteEndPoint = endPoint,
            LocalEndPoint = local,
            DefaultStreamErrorCode = StreamAbortedCode,
            DefaultCloseErrorCode = ClosedCode,
            IdleTimeout = options.IdleTimeout,
            KeepAliveInterval = options.KeepAlive,
            HandshakeTimeout = options.Handshake,
            // M.ORCH-T4842: the peer opens streams to the dialler too; .NET's client default of 0 closed the link at once.
            MaxInboundBidirectionalStreams = MaxInboundStreams,
            ClientAuthenticationOptions = MeshTls.Client(self, peerNodeId),
        }, timeout.Token);
        return new QuicPeerLink(connection, peerNodeId, self.NodeId, path, Stopwatch.GetElapsedTime(started));
    }

    /// <summary>How many bidirectional streams either end may have open from its peer at once (the server's .NET default).</summary>
    internal const int MaxInboundStreams = 100;

    internal static QuicPeerLink Accepted(QuicConnection connection, string path)
    {
        var peer = MeshTls.PeerOf(connection.RemoteCertificate);
        return new QuicPeerLink(connection, peer, peer, path, TimeSpan.Zero);
    }

    public override async ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) =>
        new CountingStream(await connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, cancel), this);

    public override async ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) =>
        new CountingStream(await inbound.Reader.ReadAsync(cancel), this);

    public override async ValueTask CloseAsync(string reason)
    {
        if (!IsOpen) return;
        MarkClosed(reason);
        try { await connection.CloseAsync(ClosedCode); }
        catch (Exception e) when (e is QuicException or ObjectDisposedException) { }
        await connection.DisposeAsync();
    }

    private async Task AcceptLoopAsync()
    {
        string reason;
        try
        {
            while (true)
            {
                var stream = await connection.AcceptInboundStreamAsync();
                if (stream.Type != QuicStreamType.Bidirectional) { await stream.DisposeAsync(); continue; }
                inbound.Writer.TryWrite(stream);
            }
        }
        catch (QuicException e) { reason = e.QuicError == QuicError.ConnectionIdle ? "idle" : e.QuicError == QuicError.ConnectionAborted ? "closed by the peer" : e.Message; }
        catch (ObjectDisposedException) { reason = "closed"; }
        catch (Exception e) { reason = e.Message; }
        inbound.Writer.TryComplete();
        if (IsOpen) await CloseAsync(reason);
    }
}

/// <summary>
/// This node's QUIC listener for peer links: every connection must present a mesh certificate the <see cref="PeerValidator"/>
/// accepts (revocation included). <see cref="AcceptAsync"/> throws for a connection whose handshake failed; the listener goes on.
/// </summary>
[SupportedOSPlatform("linux"), SupportedOSPlatform("macos"), SupportedOSPlatform("windows")]
public sealed class QuicPeerListener : IAsyncDisposable
{
    private readonly QuicListener listener;

    private QuicPeerListener(QuicListener listener) => this.listener = listener;

    public IPEndPoint LocalEndPoint => listener.LocalEndPoint;

    /// <summary>Listens at <paramref name="endPoint"/> (port <see cref="PeerLinkOptions.QuicPort"/> in service, 0 in tests).</summary>
    public static async Task<QuicPeerListener> ListenAsync(IPEndPoint endPoint, PeerLinkSecurity self, PeerLinkOptions options, CancellationToken cancel = default)
    {
        var server = new QuicServerConnectionOptions
        {
            DefaultStreamErrorCode = QuicPeerLink.StreamAbortedCode,
            DefaultCloseErrorCode = QuicPeerLink.ClosedCode,
            IdleTimeout = options.IdleTimeout,
            KeepAliveInterval = options.KeepAlive,
            HandshakeTimeout = options.Handshake,
            ServerAuthenticationOptions = MeshTls.Server(self),
        };
        return new QuicPeerListener(await QuicListener.ListenAsync(new QuicListenerOptions
        {
            ListenEndPoint = endPoint,
            ApplicationProtocols = MeshTls.Protocols,
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(server),
        }, cancel));
    }

    /// <summary>The next peer that completed the mutual handshake, as a link on <paramref name="path"/>.</summary>
    public async Task<QuicPeerLink> AcceptAsync(string path = PeerPaths.Direct, CancellationToken cancel = default)
    {
        var connection = await listener.AcceptConnectionAsync(cancel);
        try { return QuicPeerLink.Accepted(connection, path); }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => listener.DisposeAsync();
}

/// <summary>A link's stream that adds what it carries to the link's byte counts.</summary>
internal sealed class CountingStream(Stream inner, PeerLink link) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanWrite => inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => Counted(await inner.ReadAsync(buffer, cancel));
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();

    public override void Write(byte[] buffer, int offset, int count)
    {
        inner.Write(buffer, offset, count);
        link.CountSent(count);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
    {
        await inner.WriteAsync(buffer, cancel);
        link.CountSent(buffer.Length);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancel) => inner.FlushAsync(cancel);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        await base.DisposeAsync();
    }

    private int Counted(int read)
    {
        link.CountReceived(read);
        return read;
    }
}
