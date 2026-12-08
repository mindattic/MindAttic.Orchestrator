using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3701: a peer's candidates are ordered LAN, direct public, punched, overlay, relay; two nodes behind NATs that
/// only let in what they've sent to reach each other by punching at the same time; the first direct path to come up is kept (ties by
/// order), the relay only after the punch timeout, and a relayed link moves to a direct path when one comes up.</summary>
public sealed class MeshPathTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static PathOptions Paths(double punchSeconds = 2, double directRetrySeconds = 60) =>
        PathOptions.Default with { PunchTimeout = TimeSpan.FromSeconds(punchSeconds), DirectRetry = TimeSpan.FromSeconds(directRetrySeconds), Probe = TimeSpan.FromMilliseconds(20) };

    private static PunchSignal Signal(params RendezvousCandidate[] candidates) =>
        new("session-1", "PEER", candidates, null, DateTimeOffset.UtcNow);

    [Test]
    public void Candidates_are_ordered_lan_direct_punched_overlay_relay()
    {
        var lan = new LanPeerHint("PEER", [IPAddress.Parse("192.168.1.20")], 7445, [], DateTimeOffset.UtcNow);
        var signal = Signal(
            new RendezvousCandidate("public", "203.0.113.5:7445"),
            new RendezvousCandidate("lan", "192.168.1.21:7445"),
            new RendezvousCandidate("lan", "192.168.1.20:7445"),
            new RendezvousCandidate("relay", "rendezvous:443"),
            new RendezvousCandidate("public", "not an address"));

        var ordered = Candidates.Order(lan, signal, [IPEndPoint.Parse("100.64.0.9:7445")], 16);

        Assert.That(ordered.Select(c => c.Path), Is.EqualTo(new[]
        {
            PeerPaths.Lan, PeerPaths.Lan, PeerPaths.Direct, PeerPaths.Punched, PeerPaths.Overlay, PeerPaths.RelayWs,
        }));
        Assert.That(ordered[0].EndPoint, Is.EqualTo(IPEndPoint.Parse("192.168.1.20:7445")), "the LAN hint comes first; its duplicate is dropped");
        Assert.That(ordered[1].EndPoint, Is.EqualTo(IPEndPoint.Parse("192.168.1.21:7445")));
        Assert.That(ordered[3].Signal, Is.SameAs(signal));
        Assert.That(Candidates.PunchTargets(signal), Is.EqualTo(new[]
        {
            IPEndPoint.Parse("203.0.113.5:7445"), IPEndPoint.Parse("192.168.1.21:7445"), IPEndPoint.Parse("192.168.1.20:7445"),
        }));
    }

    [Test]
    public void Without_the_rendezvous_there_is_no_punch_or_relay()
    {
        var lan = new LanPeerHint("PEER", [IPAddress.Parse("192.168.1.20")], 7445, [], DateTimeOffset.UtcNow);
        Assert.That(Candidates.Order(lan, null, null, 16).Select(c => c.Path), Is.EqualTo(new[] { PeerPaths.Lan }));
        Assert.That(Candidates.Order(null, null, null, 16), Is.Empty);
    }

    [Test]
    public void Registration_offers_lan_public_and_the_punch_address()
    {
        var registered = Candidates.Registration([IPAddress.Parse("192.168.1.20"), IPAddress.Loopback], 7445, IPEndPoint.Parse("203.0.113.5:51000"));
        Assert.That(registered, Is.EqualTo(new[]
        {
            new RendezvousCandidate("lan", "192.168.1.20:7445"),
            new RendezvousCandidate("public", "203.0.113.5:7445"),
            new RendezvousCandidate("public", "203.0.113.5:51000"),
        }));
    }

    [Test]
    public async Task Simultaneous_open_punches_through_both_nats()
    {
        var net = new SimNet();
        using var a = net.Open("198.51.100.1");
        using var b = net.Open("203.0.113.7");
        var start = DateTimeOffset.UtcNow.AddMilliseconds(50);

        var fromA = HolePunch.RunAsync(a, "s1", [b.Public], start, TimeSpan.FromMilliseconds(20), Wait);
        var fromB = HolePunch.RunAsync(b, "s1", [a.Public], start.AddMilliseconds(150), TimeSpan.FromMilliseconds(20), Wait);

        Assert.That(await fromA.WaitAsync(Wait), Is.EqualTo(b.Public));
        Assert.That(await fromB.WaitAsync(Wait), Is.EqualTo(a.Public));
        Assert.That(a.Dropped + b.Dropped, Is.GreaterThan(0), "A's first probes hit B's NAT before B had sent anything, and were dropped");
    }

    [Test]
    public async Task A_punch_with_a_silent_peer_or_another_session_gives_up()
    {
        var net = new SimNet();
        using var a = net.Open("198.51.100.1");
        using var b = net.Open("203.0.113.7");

        var other = HolePunch.RunAsync(b, "another session", [a.Public], DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(400));
        var heard = await HolePunch.RunAsync(a, "s1", [b.Public], DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(400));

        Assert.That(heard, Is.Null);
        Assert.That(await other, Is.Null);
    }

    [Test]
    public void Punch_datagrams_carry_only_their_session()
    {
        var probe = HolePunch.Datagram("s1", answer: false);
        var answer = HolePunch.Datagram("s1", answer: true);
        var tag = probe.AsSpan(4, 16).ToArray();
        Assert.That(HolePunch.Read(probe, tag), Is.EqualTo(1));
        Assert.That(HolePunch.Read(answer, tag), Is.EqualTo(2));
        Assert.That(HolePunch.Read(HolePunch.Datagram("s2", answer: false), tag), Is.EqualTo(0));
        Assert.That(HolePunch.Read(probe.AsSpan(0, probe.Length - 1), tag), Is.EqualTo(0));
    }

    [Test]
    public async Task When_every_path_answers_the_order_decides()
    {
        var dialled = new ConcurrentBag<string>();
        var selector = new PathSelector(Paths());
        var link = await selector.SelectAsync(Candidates.Order(null, Signal(new RendezvousCandidate("lan", "192.168.1.20:7445"), new RendezvousCandidate("public", "203.0.113.5:7445")), null, 16),
            (c, _) => { dialled.Add(c.Path); return Task.FromResult<IPeerLink>(new FakeLink(c.Path)); });

        Assert.That(link.Metrics.Path, Is.EqualTo(PeerPaths.Lan));
        Assert.That(dialled, Does.Not.Contain(PeerPaths.RelayWs), "the relay is never dialled while a direct path is up");
    }

    [Test]
    public async Task The_first_direct_path_up_is_kept_and_the_rest_closed()
    {
        var late = new FakeLink(PeerPaths.Lan);
        var selector = new PathSelector(Paths());
        var link = await selector.SelectAsync(Candidates.Order(null, Signal(new RendezvousCandidate("lan", "192.168.1.20:7445"), new RendezvousCandidate("public", "203.0.113.5:7445")), null, 16),
            async (c, cancel) =>
            {
                if (c.Path == PeerPaths.Lan) { await Task.Delay(300, CancellationToken.None); return late; }
                if (c.Path == PeerPaths.Punched) return new FakeLink(PeerPaths.Punched);
                await Task.Delay(Timeout.Infinite, cancel);
                throw new InvalidOperationException();
            });

        Assert.That(link.Metrics.Path, Is.EqualTo(PeerPaths.Punched));
        Assert.That(await late.Closed.WaitAsync(Wait), Is.EqualTo("another path was kept"));
    }

    [Test]
    public async Task The_relay_is_the_fallback_after_the_punch_timeout()
    {
        var times = new ConcurrentDictionary<string, DateTimeOffset>();
        var started = DateTimeOffset.UtcNow;
        var selector = new PathSelector(Paths(punchSeconds: 0.5));
        var link = await selector.SelectAsync(Candidates.Order(null, Signal(new RendezvousCandidate("public", "203.0.113.5:7445")), null, 16),
            async (c, cancel) =>
            {
                times[c.Path] = DateTimeOffset.UtcNow;
                if (c.Path == PeerPaths.Direct) throw new TimeoutException("no answer");
                if (c.Path == PeerPaths.RelayWs) return new FakeLink(PeerPaths.RelayWs);
                await Task.Delay(Timeout.Infinite, cancel);
                throw new InvalidOperationException();
            }).WaitAsync(Wait);

        Assert.That(link.Metrics.Path, Is.EqualTo(PeerPaths.RelayWs));
        Assert.That(times[PeerPaths.RelayWs] - started, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(450)), "the relay waits out the punch");
    }

    [Test]
    public void No_path_at_all_names_each_failure()
    {
        var selector = new PathSelector(Paths(punchSeconds: 0.3));
        var e = Assert.ThrowsAsync<PeerUnreachableException>(() => selector.SelectAsync(
            Candidates.Order(null, Signal(new RendezvousCandidate("public", "203.0.113.5:7445")), null, 16),
            (c, _) => Task.FromException<IPeerLink>(new TimeoutException($"{c.Path} refused"))));
        Assert.That(e!.Message, Does.Contain("relay-ws: relay-ws refused").And.Contain("direct: direct refused"));
    }

    [Test]
    public async Task A_relayed_link_moves_to_a_direct_path_when_one_comes_up()
    {
        var directUp = false;
        var adopted = new TaskCompletionSource<IPeerLink>();
        var selector = new PathSelector(Paths(punchSeconds: 0.3, directRetrySeconds: 0.2));
        var signal = Signal(new RendezvousCandidate("public", "203.0.113.5:7445"));
        var dial = selector.Dialer(_ => Task.FromResult(Candidates.Order(null, signal, null, 16)),
            (c, _) => c.Path == PeerPaths.RelayWs ? Task.FromResult<IPeerLink>(new FakeLink(c.Path))
                : directUp && c.Path == PeerPaths.Direct ? Task.FromResult<IPeerLink>(new FakeLink(c.Path))
                : Task.FromException<IPeerLink>(new TimeoutException("no answer")),
            l => adopted.TrySetResult(l));

        var relayed = await dial(CancellationToken.None);
        Assert.That(relayed.Metrics.Path, Is.EqualTo(PeerPaths.RelayWs));
        directUp = true;

        var moved = await adopted.Task.WaitAsync(Wait);
        Assert.That(moved.Metrics.Path, Is.EqualTo(PeerPaths.Direct));
        Assert.That(await relayed.Closed.WaitAsync(Wait), Is.EqualTo("a direct path came up"));
    }

    [Test]
    public async Task Answering_a_signal_leaves_a_direct_link_alone()
    {
        var selector = new PathSelector(Paths());
        var current = new FakeLink(PeerPaths.Lan);
        var dialled = 0;
        await selector.AnswerAsync(Signal(new RendezvousCandidate("public", "203.0.113.5:7445")), null, current,
            (c, _) => { Interlocked.Increment(ref dialled); return Task.FromResult<IPeerLink>(new FakeLink(c.Path)); }, _ => { });
        Assert.That(dialled, Is.Zero);
        Assert.That(current.IsOpen, Is.True);
    }

    private sealed class FakeLink(string path) : PeerLink("PEER", "SELF", "fake", path, TimeSpan.Zero)
    {
        public override ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public override ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();

        public override ValueTask CloseAsync(string reason)
        {
            MarkClosed(reason);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Machines each behind its own NAT that maps one private socket to one public port for every destination and lets a
    /// datagram in only from an address the socket has already sent to (port-restricted cone).</summary>
    private sealed class SimNet
    {
        private readonly ConcurrentDictionary<IPEndPoint, SimSocket> sockets = new();
        private int nextPort = 40000;

        public SimSocket Open(string publicIp)
        {
            var socket = new SimSocket(this, new IPEndPoint(IPAddress.Parse(publicIp), Interlocked.Increment(ref nextPort)));
            sockets[socket.Public] = socket;
            return socket;
        }

        public void Deliver(SimSocket from, byte[] datagram, IPEndPoint to)
        {
            if (!sockets.TryGetValue(to, out var dest)) return;
            if (dest.HasSentTo(from.Public)) dest.Inbox.Writer.TryWrite((datagram, from.Public));
            else Interlocked.Increment(ref dest.Dropped);
        }
    }

    private sealed class SimSocket(SimNet net, IPEndPoint publicAt) : IPunchSocket
    {
        private readonly ConcurrentDictionary<IPEndPoint, byte> sentTo = new();
        public readonly Channel<(byte[], IPEndPoint)> Inbox = Channel.CreateUnbounded<(byte[], IPEndPoint)>();
        public int Dropped;

        public IPEndPoint Public => publicAt;
        public IPEndPoint LocalEndPoint { get; } = new(IPAddress.Parse("192.168.1.2"), 7448);

        public bool HasSentTo(IPEndPoint to) => sentTo.ContainsKey(to);

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint to, CancellationToken cancel)
        {
            sentTo[to] = 0;
            net.Deliver(this, datagram.ToArray(), to);
            return ValueTask.CompletedTask;
        }

        public ValueTask<(byte[] Datagram, IPEndPoint From)> ReceiveAsync(CancellationToken cancel) => Inbox.Reader.ReadAsync(cancel);

        public void Dispose() => Inbox.Writer.TryComplete();
    }
}
