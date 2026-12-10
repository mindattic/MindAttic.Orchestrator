using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>A UDP socket a punch runs on: a real one (<see cref="UdpPunchSocket"/>) or a simulated one in tests.</summary>
public interface IPunchSocket : IDisposable
{
    IPEndPoint LocalEndPoint { get; }

    ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint to, CancellationToken cancel);

    ValueTask<(byte[] Datagram, IPEndPoint From)> ReceiveAsync(CancellationToken cancel);
}

/// <summary>A plain IPv4 UDP socket bound to one port.</summary>
public sealed class UdpPunchSocket(int port) : IPunchSocket
{
    private readonly UdpClient client = new(new IPEndPoint(IPAddress.Any, port));

    public IPEndPoint LocalEndPoint => (IPEndPoint)client.Client.LocalEndPoint!;

    public async ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint to, CancellationToken cancel) => await client.SendAsync(datagram, to, cancel);

    public async ValueTask<(byte[] Datagram, IPEndPoint From)> ReceiveAsync(CancellationToken cancel)
    {
        var got = await client.ReceiveAsync(cancel);
        return (got.Buffer, got.RemoteEndPoint);
    }

    public void Dispose() => client.Dispose();
}

/// <summary>
/// UDP hole punching (M.ORCH-T3701, docs/electron/mesh-transport.md sections 6 and 8). Both peers get the rendezvous's
/// <see cref="PunchSignal"/> with one session id and start time; at that time each sends small probes to every one of the other's
/// addresses from its punch port. A probe going out opens the sender's NAT toward the peer, so once both have sent, the other's
/// probes get in; whoever hears one answers it, and both learn the address the other's traffic really comes from. A probe is only
/// a hint (it carries a tag of the session id, no secret): the link that follows is still decided by mutual TLS.
/// </summary>
public static class HolePunch
{
    private static ReadOnlySpan<byte> Magic => "MPH1"u8;
    private const int TagSize = 16;
    private const byte ProbeType = 1, AnswerType = 2;

    /// <summary>The probe or answer datagram of <paramref name="sessionId"/>.</summary>
    public static byte[] Datagram(string sessionId, bool answer)
    {
        var packet = new byte[Magic.Length + TagSize + 1];
        Magic.CopyTo(packet);
        Tag(sessionId).CopyTo(packet, Magic.Length);
        packet[^1] = answer ? AnswerType : ProbeType;
        return packet;
    }

    /// <summary>Whether <paramref name="datagram"/> is a probe (1) or answer (2) of the session with tag <paramref name="tag"/>; 0 when
    /// it is neither.</summary>
    public static int Read(ReadOnlySpan<byte> datagram, ReadOnlySpan<byte> tag) =>
        datagram.Length == Magic.Length + TagSize + 1 && datagram.StartsWith(Magic) && datagram.Slice(Magic.Length, TagSize).SequenceEqual(tag)
            && datagram[^1] is ProbeType or AnswerType
            ? datagram[^1] : 0;

    private static byte[] Tag(string sessionId) => SHA256.HashData(Encoding.UTF8.GetBytes(sessionId))[..TagSize];

    /// <summary>Punches toward <paramref name="targets"/> from <paramref name="socket"/>: from <paramref name="startAt"/>, a probe to
    /// each every <paramref name="interval"/> until one of the peer's probes or answers arrives, answering every probe heard.
    /// Returns the address the peer was heard from, or null when nothing came within <paramref name="timeout"/> of the start.</summary>
    public static async Task<IPEndPoint?> RunAsync(IPunchSocket socket, string sessionId, IReadOnlyList<IPEndPoint> targets, DateTimeOffset startAt,
        TimeSpan interval, TimeSpan timeout, CancellationToken cancel = default)
    {
        var lead = startAt - DateTimeOffset.UtcNow;
        if (lead < TimeSpan.Zero) lead = TimeSpan.Zero;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(lead + timeout);
        var tag = Tag(sessionId);
        var heard = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listening = ListenAsync(socket, tag, Datagram(sessionId, answer: true), heard, stop.Token);
        try
        {
            await Task.Delay(lead, stop.Token);
            var probe = Datagram(sessionId, answer: false);
            while (!heard.Task.IsCompleted)
            {
                // The loop's own end at the timeout (M.ORCH-T4312): past it the delay below is already cancelled and WhenAny
                // returns at once without throwing, so with no target, or a socket whose send doesn't look at the token, this
                // never ended and never waited.
                stop.Token.ThrowIfCancellationRequested();
                foreach (var target in targets)
                    try { await socket.SendAsync(probe, target, stop.Token); }
                    catch (SocketException) { }
                await Task.WhenAny(heard.Task, Task.Delay(interval, stop.Token));
            }
            return await heard.Task;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return heard.Task.IsCompletedSuccessfully ? heard.Task.Result : null;
        }
        finally
        {
            stop.Cancel();
            try { await listening; }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
    }

    private static async Task ListenAsync(IPunchSocket socket, byte[] tag, byte[] answer, TaskCompletionSource<IPEndPoint> heard, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            (byte[] Datagram, IPEndPoint From) got;
            try { got = await socket.ReceiveAsync(stop); }
            catch (SocketException) { continue; }
            var type = Read(got.Datagram, tag);
            if (type == 0) continue;
            if (type == ProbeType)
                try { await socket.SendAsync(answer, got.From, stop); }
                catch (SocketException) { }
            heard.TrySetResult(got.From);
        }
    }
}

/// <summary>
/// This node's punch port (<c>MeshPunchPort</c>). System.Net.Quic can't take over a socket that already exists, so the strategy
/// is a hand-over: the punch runs on a plain UDP socket bound to the punch port (the port whose public address the node registers
/// through the rendezvous's echo, <see cref="ObserveAsync"/>), the socket is closed, and QUIC binds the same port while the NAT
/// mapping the probes opened is still live. The lower NodeId of the pair dials from it (<see cref="RelayClient.IsTlsClient"/>, the
/// same rule as the relay), the other accepts one connection on it. One punch runs at a time; while a punched link holds the port,
/// another peer that needs a punch goes to the relay and the direct retry tries again later.
/// </summary>
public sealed class PunchPort(int port, Func<int, IPunchSocket>? open = null)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Func<int, IPunchSocket> open = open ?? (p => new UdpPunchSocket(p));

    public int Port => port;

    /// <summary>The public address the rendezvous's echo at <paramref name="echo"/> sees this port at, checked against
    /// <paramref name="rendezvousKey"/>; null when no valid answer comes within <paramref name="timeout"/>.</summary>
    public async Task<IPEndPoint?> ObserveAsync(IPEndPoint echo, ECDsa rendezvousKey, TimeSpan timeout, CancellationToken cancel = default)
    {
        await gate.WaitAsync(cancel);
        try
        {
            using var socket = open(port);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stop.CancelAfter(timeout);
            var request = ReflexiveEcho.Request(out var nonce);
            await socket.SendAsync(request, echo, stop.Token);
            while (true)
            {
                var got = await socket.ReceiveAsync(stop.Token);
                if (got.From.Equals(echo) && ReflexiveEcho.ReadAnswer(got.Datagram, nonce, rendezvousKey, DateTimeOffset.UtcNow, timeout) is { } seen)
                    return seen;
            }
        }
        catch (Exception e) when ((e is OperationCanceledException or SocketException) && !cancel.IsCancellationRequested)
        {
            return null;
        }
        finally { gate.Release(); }
    }

    /// <summary>Punches toward the peer of <paramref name="signal"/> and brings a QUIC link up over the punched path (see the class
    /// summary for who dials). Throws when the punch gets no answer within <paramref name="timeout"/> or the link fails.</summary>
    public async Task<IPeerLink> LinkAsync(PunchSignal signal, PeerLinkSecurity self, PeerLinkOptions options, TimeSpan probe, TimeSpan timeout, CancellationToken cancel = default)
    {
        var targets = Candidates.PunchTargets(signal).Where(t => t.AddressFamily == AddressFamily.InterNetwork).ToList();
        await gate.WaitAsync(cancel);
        try
        {
            IPEndPoint local;
            IPEndPoint? peer;
            using (var socket = open(port))
            {
                local = socket.LocalEndPoint;
                peer = await HolePunch.RunAsync(socket, signal.SessionId, targets, signal.StartAt, probe, timeout, cancel);
            }
            if (peer is null) throw new TimeoutException($"no answer to the hole punch within {timeout.TotalSeconds:0} s");
            if (!QuicPlatform.Available) throw new PlatformNotSupportedException("QUIC isn't available on this OS");
            if (RelayClient.IsTlsClient(self.NodeId, signal.PeerNodeId))
                return await QuicPeerLink.DialAsync(peer, signal.PeerNodeId, PeerPaths.Punched, self, options, cancel, local);
            await using var listener = await QuicPeerListener.ListenAsync(local, self, options, cancel);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(options.Handshake);
            var link = await listener.AcceptAsync(PeerPaths.Punched, wait.Token);
            if (link.PeerNodeId == signal.PeerNodeId) return link;
            await link.CloseAsync("not the peer the punch was for");
            throw new AuthenticationException("the punched connection came from another node");
        }
        finally { gate.Release(); }
    }
}
