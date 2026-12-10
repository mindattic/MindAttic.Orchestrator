using System.Buffers;
using System.Net;
using System.Net.Sockets;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// SQL over the mesh on the <see cref="ChannelKinds.DbTunnel"/> channel (M.ORCH-T4510, docs/electron/mesh-transport.md section 9).
/// A node's connection string points at <see cref="Listen"/>'s port on 127.0.0.1; every connection accepted there opens a
/// db-tunnel channel on the link to the database's node (the rendezvous, M.ORCH-T4506 option a), and the bytes are copied both
/// ways until either side closes. That node serves the channel (<see cref="Register"/>) by connecting it to one configured
/// loopback SQL port, so SQL Server listens on loopback only. SQL keeps its own logins and TLS; the tunnel adds the link's mesh
/// authentication in front. The bytes are never read, parsed or logged; only their counts go on the channel's flow counter.
/// </summary>
public sealed class DbTunnel : IAsyncDisposable
{
    private const int BufferSize = 16 * 1024;

    private readonly TcpListener listener;
    private readonly ChannelRegistry channels;
    private readonly Func<IPeerLink?> link;
    private readonly Action<string>? log;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task accepting;

    private DbTunnel(TcpListener listener, ChannelRegistry channels, Func<IPeerLink?> link, Action<string>? log)
    {
        this.listener = listener;
        this.channels = channels;
        this.link = link;
        this.log = log;
        accepting = AcceptAsync(stopping.Token);
    }

    /// <summary>The 127.0.0.1 port the tunnel listens on, the one <see cref="Listen"/> was given or, for 0, the one it was handed.</summary>
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Listens on 127.0.0.1:<paramref name="port"/> (0 for any free port) and tunnels each connection over the link
    /// <paramref name="link"/> names at the time (the database node's, or null while there is none, which closes the connection).</summary>
    public static DbTunnel Listen(ChannelRegistry channels, Func<IPeerLink?> link, int port, Action<string>? log = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return new DbTunnel(listener, channels, link, log);
    }

    /// <summary>Serves the db-tunnel channel on <paramref name="channels"/> for peers <paramref name="allowed"/> lets in: each
    /// channel is connected to 127.0.0.1:<paramref name="sqlPort"/> and pumped until either side closes.</summary>
    public static void Register(ChannelRegistry channels, Func<string, bool> allowed, int sqlPort, Action<string>? log = null) =>
        channels.Register(ChannelKinds.DbTunnel, async (channel, cancel) =>
        {
            using var sql = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            try { await sql.ConnectAsync(IPAddress.Loopback, sqlPort, cancel); }
            catch (SocketException e)
            {
                log?.Invoke($"db-tunnel from {Short(channel.PeerNodeId)}: SQL on 127.0.0.1:{sqlPort} refused ({e.SocketErrorCode})");
                return;
            }
            await PumpAsync(sql.GetStream(), channel, cancel);
        }, allowed);

    private async Task AcceptAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(cancel); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = TunnelAsync(client, cancel);
        }
    }

    private async Task TunnelAsync(TcpClient client, CancellationToken cancel)
    {
        using (client)
        {
            client.NoDelay = true;
            if (link() is not { } peer)
            {
                log?.Invoke("db-tunnel: no link to the database node, connection closed");
                return;
            }
            PeerChannel channel;
            try { channel = await channels.OpenAsync(peer, ChannelKinds.DbTunnel, cancel: cancel); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log?.Invoke($"db-tunnel to {Short(peer.PeerNodeId)} not opened: {e.Message}");
                return;
            }
            catch (OperationCanceledException) { return; }
            await using (channel)
                await PumpAsync(client.GetStream(), channel, cancel);
        }
    }

    /// <summary>Copies bytes between <paramref name="local"/> and the channel's stream both ways until either side ends, then
    /// closes both.</summary>
    private static async Task PumpAsync(NetworkStream local, PeerChannel channel, CancellationToken cancel)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var outward = CopyAsync(local, channel.Stream, channel.CountSent, done.Token);
        var inward = CopyAsync(channel.Stream, local, channel.CountReceived, done.Token);
        await Task.WhenAny(outward, inward);
        done.Cancel();
        local.Close();
        await channel.DisposeAsync();
        await Task.WhenAll(outward, inward);
    }

    private static async Task CopyAsync(Stream from, Stream to, Action<int> count, CancellationToken cancel)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer.AsMemory(0, BufferSize), cancel)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), cancel);
                await to.FlushAsync(cancel);
                count(read);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException
            or System.Net.Quic.QuicException or InvalidOperationException) { }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;

    public async ValueTask DisposeAsync()
    {
        if (stopping.IsCancellationRequested) return;
        stopping.Cancel();
        listener.Stop();
        try { await accepting; }
        catch (Exception) { }
    }
}
