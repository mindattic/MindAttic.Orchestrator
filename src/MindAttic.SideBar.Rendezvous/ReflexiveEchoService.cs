using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Rendezvous;

/// <summary>Answers <see cref="ReflexiveEcho"/> requests on UDP <paramref name="port"/> with the signed address each came from
/// (M.ORCH-T3697). Anything that isn't a well-formed request gets no answer, nor does a source over
/// <paramref name="rate"/> (M.ORCH-T5193).</summary>
internal sealed class ReflexiveEchoService(string bind, int port, ECDsa key, SourceRate rate, ILogger<ReflexiveEchoService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(bind), port));
        while (!stop.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try { received = await udp.ReceiveAsync(stop); }
            catch (OperationCanceledException) { break; }
            catch (SocketException e) { log.LogDebug("echo receive: {Error}", e.SocketErrorCode); continue; }
            if (ReflexiveEcho.ReadRequest(received.Buffer) is not { } nonce || !rate.Allow(JoinMailbox.Source(received.RemoteEndPoint.Address))) continue;
            try { await udp.SendAsync(ReflexiveEcho.Answer(nonce, received.RemoteEndPoint, DateTimeOffset.UtcNow, key), received.RemoteEndPoint, stop); }
            catch (SocketException e) { log.LogDebug("echo send: {Error}", e.SocketErrorCode); }
        }
    }
}
