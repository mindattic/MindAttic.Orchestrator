using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// How a node connects to a rendezvous (M.ORCH-T5182, docs/electron/mesh-transport.md section 6), for <see cref="RendezvousClient"/>
/// and <see cref="RelayClient"/> alike. The name is resolved on every connection and no connection is kept for the next request, so a
/// host whose address changed is reached at its new one on the next registration or relay dial. Who it is comes only from
/// <see cref="PeerLinkSecurity.CheckRendezvous"/>: its name and address are never compared with anything.
/// </summary>
internal static class RendezvousDial
{
    /// <summary>A handler presenting <paramref name="self"/>'s certificate over TLS 1.3. <paramref name="proved"/> hears each certificate
    /// the rendezvous showed and what was decided about it; <paramref name="resolve"/> is the OS resolver unless given.</summary>
    public static SocketsHttpHandler Handler(PeerLinkSecurity self, Action<X509Certificate2, PeerCheck>? proved = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        resolve ??= Dns.GetHostAddressesAsync;
        return new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = async (context, cancel) =>
                await ConnectAsync(await resolve(context.DnsEndPoint.Host, cancel).ConfigureAwait(false), context.DnsEndPoint, cancel).ConfigureAwait(false),
            SslOptions =
            {
                ClientCertificateContext = self.Certificate,
                EnabledSslProtocols = SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, chain, _) =>
                {
                    if (cert is not X509Certificate2 leaf) return false;
                    var check = self.CheckRendezvous(leaf, chain?.ChainPolicy.ExtraStore);
                    proved?.Invoke(leaf, check);
                    return check.Ok;
                },
            },
        };
    }

    /// <summary>The first of <paramref name="addresses"/> that takes a connection, tried in order.</summary>
    private static async Task<Stream> ConnectAsync(IPAddress[] addresses, DnsEndPoint to, CancellationToken cancel)
    {
        Exception? last = null;
        foreach (var address in addresses.Where(a => !Candidates.Refused(a)))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, to.Port), cancel).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception e)
            {
                socket.Dispose();
                if (e is not SocketException) throw;
                last = e;
            }
        }
        throw last ?? new IOException($"{to.Host} has no address this node may use");
    }
}
