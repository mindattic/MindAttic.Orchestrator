using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>A link's measurements: the round trip (the handshake's until something measures it better), the bytes carried each
/// way in its streams, the carrier (<c>quic</c> or <c>wss</c>) and the path (<see cref="PeerPaths"/>).</summary>
public sealed record PeerLinkMetrics(TimeSpan Rtt, long BytesSent, long BytesReceived, string Carrier, string Path);

/// <summary>The paths a link can take (docs/electron/mesh-transport.md section 8), in the order the link manager tries them.</summary>
public static class PeerPaths
{
    public const string Lan = "lan", Direct = "direct", Punched = "punched", Overlay = "overlay", Relay = "relay", RelayWs = "relay-ws";
}

/// <summary>
/// One authenticated, encrypted connection to one mesh peer (M.ORCH-T3700, docs/electron/mesh-transport.md section 8): mutual
/// TLS 1.3 with ALPN <see cref="RelayClient.Alpn"/>, over QUIC (<see cref="QuicPeerLink"/>) or inside a WebSocket
/// (<see cref="WssPeerLink"/>). Either carrier offers the same bidirectional streams, which channels (M.ORCH-T3702) are built on.
/// </summary>
public interface IPeerLink : IAsyncDisposable
{
    /// <summary>The peer's NodeId, taken from the certificate it proved at the handshake.</summary>
    string PeerNodeId { get; }

    /// <summary>The NodeId of the side that dialled this link (for keeping one link per pair).</summary>
    string DialledBy { get; }

    /// <summary>Whether the link is still up.</summary>
    bool IsOpen { get; }

    /// <summary>Completes with the reason once the link is closed, by either side or by its carrier.</summary>
    Task<string> Closed { get; }

    PeerLinkMetrics Metrics { get; }

    /// <summary>The peer's address at the other end of the carrier, when the carrier knows it (QUIC does).</summary>
    System.Net.IPEndPoint? Remote => null;

    /// <summary>Opens a new bidirectional stream to the peer.</summary>
    ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default);

    /// <summary>The next stream the peer opened; throws once the link is closed.</summary>
    ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default);

    /// <summary>Records a round trip measured over the link (the rpc channel's ping).</summary>
    void ReportRtt(TimeSpan rtt);

    ValueTask CloseAsync(string reason);
}

/// <summary>What a node proves and checks on every link: its NodeId and certificate (with its issuer chain), the
/// <see cref="PeerValidator"/> that decides a peer's certificate, and the roster's revocation answer it was built with.</summary>
public sealed record PeerLinkSecurity(string NodeId, SslStreamCertificateContext Certificate, PeerValidator Validator, Func<string, bool> Refuses)
{
    /// <summary>The security of a node holding <paramref name="certificate"/> in the mesh of <paramref name="root"/>, refusing what
    /// <paramref name="roster"/> revokes on every handshake.</summary>
    public static PeerLinkSecurity For(X509Certificate2 root, SslStreamCertificateContext certificate, RosterStore roster) =>
        new(NodeKeys.NodeId(certificate.TargetCertificate), certificate, new PeerValidator(root, roster.Refuses), roster.Refuses);
}

/// <summary>A link's numbers, each a bounded setting (docs/electron/mesh-transport.md section 13).</summary>
public sealed record PeerLinkOptions(int QuicPort, TimeSpan IdleTimeout, TimeSpan KeepAlive, TimeSpan Handshake, TimeSpan RetryMin, TimeSpan RetryMax)
{
    /// <summary>The credit window, in bytes, each stream of the WebSocket carrier grants its sender (M.ORCH-T3702).</summary>
    public int ChannelWindow { get; init; } = ChannelOptions.Default.Window;

    public static PeerLinkOptions From(OrchestratorSettings s) => new(
        s.MeshQuicPort,
        TimeSpan.FromSeconds(s.MeshLinkIdleSeconds),
        TimeSpan.FromSeconds(s.MeshLinkKeepAliveSeconds),
        TimeSpan.FromSeconds(s.MeshLinkHandshakeSeconds),
        TimeSpan.FromMilliseconds(s.MeshLinkRetryMinMs),
        TimeSpan.FromSeconds(Math.Max(s.MeshLinkRetryMaxSeconds, s.MeshLinkRetryMinMs / 1000.0)))
    {
        ChannelWindow = ChannelOptions.From(s).Window,
    };

    public static PeerLinkOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>What both carriers share: identity, metrics and the close signal.</summary>
public abstract class PeerLink(string peerNodeId, string dialledBy, string carrier, string path, TimeSpan handshake) : IPeerLink
{
    private readonly TaskCompletionSource<string> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long sent, received, rttTicks = handshake.Ticks;

    public string PeerNodeId { get; } = peerNodeId;
    public string DialledBy { get; } = dialledBy;
    public bool IsOpen => !closed.Task.IsCompleted;
    public Task<string> Closed => closed.Task;
    public PeerLinkMetrics Metrics => new(TimeSpan.FromTicks(Interlocked.Read(ref rttTicks)), Interlocked.Read(ref sent), Interlocked.Read(ref received), carrier, path);

    public void ReportRtt(TimeSpan rtt) => Interlocked.Exchange(ref rttTicks, rtt.Ticks);

    public virtual System.Net.IPEndPoint? Remote => null;

    /// <summary>The link's Flow counter (M.ORCH-T3931), set by the manager that adopts it; none until then.</summary>
    internal Flow.FlowCounter? Flow { get; set; }

    internal void CountSent(int bytes)
    {
        Interlocked.Add(ref sent, bytes);
        Flow?.Sent(bytes);
    }

    internal void CountReceived(int bytes)
    {
        Interlocked.Add(ref received, bytes);
        if (bytes > 0) Flow?.Received(bytes);
    }

    /// <summary>Marks the link closed with <paramref name="reason"/>; the first reason wins.</summary>
    protected void MarkClosed(string reason) => closed.TrySetResult(reason);

    public abstract ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default);
    public abstract ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default);
    public abstract ValueTask CloseAsync(string reason);
    public ValueTask DisposeAsync() => CloseAsync("closed");
}

/// <summary>The mutual TLS 1.3 every link runs (and the relay's end-to-end TLS): the mesh certificate both ways, ALPN
/// <see cref="RelayClient.Alpn"/>, no online revocation check (the roster answers revocation inside the validator).</summary>
internal static class MeshTls
{
    public static readonly List<SslApplicationProtocol> Protocols = [new(RelayClient.Alpn)];

    public static bool Accepts(PeerValidator mesh, X509Certificate? cert, X509Chain? chain, string? expectedNodeId) =>
        cert is X509Certificate2 leaf && mesh.Validate(leaf, chain?.ChainPolicy.ExtraStore, expectedNodeId).Ok;

    public static SslClientAuthenticationOptions Client(PeerLinkSecurity self, string peerNodeId) => new()
    {
        TargetHost = peerNodeId,
        ClientCertificateContext = self.Certificate,
        EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13,
        ApplicationProtocols = Protocols,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, chain, _) => Accepts(self.Validator, cert, chain, peerNodeId),
    };

    public static SslServerAuthenticationOptions Server(PeerLinkSecurity self) => new()
    {
        ServerCertificateContext = self.Certificate,
        ClientCertificateRequired = true,
        EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13,
        ApplicationProtocols = Protocols,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, chain, _) => Accepts(self.Validator, cert, chain, null),
    };

    /// <summary>The NodeId of the certificate the peer proved.</summary>
    public static string PeerOf(X509Certificate? remote) =>
        remote is X509Certificate2 leaf ? NodeKeys.NodeId(leaf) : throw new System.Security.Authentication.AuthenticationException("the peer presented no certificate");
}
