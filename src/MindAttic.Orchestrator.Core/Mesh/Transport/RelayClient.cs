using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// A node's side of the relay (M.ORCH-T3698, docs/electron/mesh-transport.md section 6). <see cref="ConnectAsync"/> opens a
/// mutual-TLS WebSocket to the rendezvous's <c>/relay/{session}</c> naming the peer; once the peer does the same, the stream carries
/// bytes to and from it. <see cref="SecureAsync"/> then runs the nodes' own end-to-end mutual TLS 1.3 through that stream, so the
/// relay carries only ciphertext. The node with the lower NodeId is the TLS client.
/// </summary>
public static class RelayClient
{
    /// <summary>The ALPN of the node-to-node link, the same on every carrier.</summary>
    public const string Alpn = "mindattic-mesh/1";

    /// <summary>The relay address for session <paramref name="sessionId"/> toward <paramref name="peerNodeId"/> on the rendezvous at
    /// <paramref name="rendezvous"/> (its https or wss base address).</summary>
    public static Uri RelayUri(Uri rendezvous, string sessionId, string peerNodeId)
    {
        var builder = new UriBuilder(new Uri(rendezvous, "relay/" + Uri.EscapeDataString(sessionId)))
        {
            Scheme = rendezvous.Scheme is "https" or "wss" ? "wss" : "ws",
            Query = "peer=" + Uri.EscapeDataString(peerNodeId),
        };
        return builder.Uri;
    }

    /// <summary>True when <paramref name="selfNodeId"/> opens the end-to-end TLS toward <paramref name="peerNodeId"/>.</summary>
    public static bool IsTlsClient(string selfNodeId, string peerNodeId) => string.CompareOrdinal(selfNodeId, peerNodeId) < 0;

    /// <summary>Opens the relay stream, presenting <paramref name="self"/> (this node's certificate, key and issuer chain) to the
    /// rendezvous and accepting the rendezvous only when <paramref name="mesh"/> does.</summary>
    public static async Task<Stream> ConnectAsync(Uri rendezvous, string sessionId, string peerNodeId, SslStreamCertificateContext self, PeerValidator mesh, CancellationToken cancel = default)
    {
        var handler = new SocketsHttpHandler
        {
            SslOptions =
            {
                ClientCertificateContext = self,
                EnabledSslProtocols = SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, chain, _) => Accepts(mesh, cert, chain, null),
            },
        };
        var socket = new ClientWebSocket();
        try
        {
            using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
            await socket.ConnectAsync(RelayUri(rendezvous, sessionId, peerNodeId), invoker, cancel);
            return WebSocketStream.Create(socket, WebSocketMessageType.Binary, ownsWebSocket: true);
        }
        catch
        {
            socket.Dispose();
            handler.Dispose();
            throw;
        }
    }

    /// <summary>Runs the end-to-end mutual TLS 1.3 with <paramref name="peerNodeId"/> over <paramref name="relayed"/>: the peer must
    /// be that node and a member of <paramref name="mesh"/>. The returned stream owns <paramref name="relayed"/>.</summary>
    public static async Task<SslStream> SecureAsync(Stream relayed, string selfNodeId, string peerNodeId, SslStreamCertificateContext self, PeerValidator mesh, CancellationToken cancel = default)
    {
        var ssl = new SslStream(relayed, leaveInnerStreamOpen: false);
        try
        {
            RemoteCertificateValidationCallback check = (_, cert, chain, _) => Accepts(mesh, cert, chain, peerNodeId);
            if (IsTlsClient(selfNodeId, peerNodeId))
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = peerNodeId,
                    ClientCertificateContext = self,
                    EnabledSslProtocols = SslProtocols.Tls13,
                    ApplicationProtocols = [new SslApplicationProtocol(Alpn)],
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = check,
                }, cancel);
            else
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = self,
                    ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls13,
                    ApplicationProtocols = [new SslApplicationProtocol(Alpn)],
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = check,
                }, cancel);
            return ssl;
        }
        catch
        {
            await ssl.DisposeAsync();
            throw;
        }
    }

    private static bool Accepts(PeerValidator mesh, X509Certificate? cert, X509Chain? chain, string? expectedNodeId) =>
        cert is X509Certificate2 leaf && mesh.Validate(leaf, chain?.ChainPolicy.ExtraStore, expectedNodeId).Ok;
}
