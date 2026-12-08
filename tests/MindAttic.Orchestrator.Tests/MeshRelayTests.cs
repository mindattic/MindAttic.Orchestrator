using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3698: the relay pairs two nodes of one mesh by session id, holds each node to its rate, daily and session
/// allowances, and carries only the nodes' own end-to-end TLS, so what it relays is unreadable to it.</summary>
public sealed class MeshRelayTests
{
    private const string Mesh = "mesh-a", Session = "0123456789abcdef0123456789abcdef";
    private static readonly RelayLimits Limits = new(20, 50, 8, TimeSpan.FromSeconds(5));

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    /// <summary>One end of an in-memory connection; <paramref name="seen"/> records every byte read from it.</summary>
    private sealed class Duplex(Stream input, Stream output, MemoryStream? seen = null) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            var read = await input.ReadAsync(buffer, cancel);
            if (seen is not null) lock (seen) seen.Write(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default) => output.WriteAsync(buffer, cancel);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => output.WriteAsync(buffer, offset, count, cancel);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override Task FlushAsync(CancellationToken cancel) => output.FlushAsync(cancel);
        public override void Flush() => output.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) { input.Dispose(); output.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>A node's end and the relay's end of one connection.</summary>
    private static (Stream Node, Stream Relay) Wire(MemoryStream? seenByRelay = null)
    {
        var up = new Pipe();
        var down = new Pipe();
        return (new Duplex(down.Reader.AsStream(), up.Writer.AsStream()), new Duplex(up.Reader.AsStream(), down.Writer.AsStream(), seenByRelay));
    }

    private static async Task<byte[]> ReadExactly(Stream stream, int count)
    {
        var buffer = new byte[count];
        await stream.ReadExactlyAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        return buffer;
    }

    [Test]
    public async Task Pairing_SplicesTheTwoSidesOfASession_BothWays()
    {
        var hub = new RelayHub(Limits);
        var (a, aRelay) = Wire();
        var (b, bRelay) = Wire();
        var first = hub.JoinAsync(Mesh, "a1", "a2", Session, aRelay);
        Assert.That(first.IsCompleted, Is.False, "the first side waits for its peer");
        var second = hub.JoinAsync(Mesh, "a2", "a1", Session, bRelay);

        await a.WriteAsync("ping"u8.ToArray());
        await a.FlushAsync();
        Assert.That(await ReadExactly(b, 4), Is.EqualTo("ping"u8.ToArray()));
        await b.WriteAsync("pong!"u8.ToArray());
        await b.FlushAsync();
        Assert.That(await ReadExactly(a, 5), Is.EqualTo("pong!"u8.ToArray()));

        a.Dispose();
        Assert.That(await second.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(RelayOutcome.Closed));
        Assert.That(await first.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(RelayOutcome.Closed));
        var metrics = hub.Metrics().ToDictionary(m => m.NodeId);
        Assert.That(metrics["a1"].BytesIn, Is.EqualTo(4));
        Assert.That(metrics["a1"].BytesOut, Is.EqualTo(5));
        Assert.That(metrics["a2"].BytesIn, Is.EqualTo(5));
        Assert.That(metrics["a1"].Sessions, Is.EqualTo(1));
        Assert.That(metrics["a2"].Active, Is.Zero);
    }

    [Test]
    public async Task Pairing_RefusesAThirdNode_AndANodeNamingItself()
    {
        var hub = new RelayHub(Limits);
        var first = hub.JoinAsync(Mesh, "a1", "a2", Session, Wire().Relay);
        Assert.That(await hub.JoinAsync(Mesh, "a3", "a1", Session, Wire().Relay), Is.EqualTo(RelayOutcome.Refused));
        Assert.That(await first.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(RelayOutcome.Refused), "the session is spoiled for both");
        Assert.That(await hub.JoinAsync(Mesh, "a1", "a1", "fedcba9876543210", Wire().Relay), Is.EqualTo(RelayOutcome.Refused));
        Assert.That(await hub.JoinAsync(Mesh, "a1", "a2", "bad id!", Wire().Relay), Is.EqualTo(RelayOutcome.Refused));
    }

    [Test]
    public async Task Pairing_NeverCrossesMeshes_AndAnUnpairedSideGivesUp()
    {
        var hub = new RelayHub(Limits with { PairTimeout = TimeSpan.FromMilliseconds(200) });
        var mine = hub.JoinAsync(Mesh, "a1", "a2", Session, Wire().Relay);
        var other = hub.JoinAsync("mesh-b", "a2", "a1", Session, Wire().Relay);
        Assert.That(await mine.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(RelayOutcome.Unpaired));
        Assert.That(await other.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(RelayOutcome.Unpaired));
        Assert.That(hub.Metrics().Single(m => m.MeshId == Mesh).Drops, Is.EqualTo(1));
    }

    [Test]
    public async Task Quota_CapsSessionsPerNode()
    {
        var hub = new RelayHub(Limits with { SessionsPerNode = 1, PairTimeout = TimeSpan.FromSeconds(5) });
        using var stop = new CancellationTokenSource();
        var waiting = hub.JoinAsync(Mesh, "a1", "a2", Session, Wire().Relay, stop.Token);
        Assert.That(await hub.JoinAsync(Mesh, "a1", "a3", "fedcba9876543210", Wire().Relay), Is.EqualTo(RelayOutcome.Busy));
        await stop.CancelAsync();
        Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(RelayOutcome.Unpaired));
    }

    [Test]
    public void Quota_HoldsANodeToItsRate()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        var quota = new RelayQuota(8, 50, clock); // 8 Mbps: a million bytes a second, a one-second burst
        Assert.That(quota.Charge(1_000_000).Wait, Is.EqualTo(TimeSpan.Zero), "the burst is free");
        Assert.That(quota.Charge(500_000).Wait, Is.EqualTo(TimeSpan.FromSeconds(0.5)));
        clock.Advance(TimeSpan.FromSeconds(1.5));
        Assert.That(quota.Charge(1_000_000).Wait, Is.EqualTo(TimeSpan.Zero), "refilled, but never past one second's worth");
        Assert.That(quota.Charge(1).Wait, Is.GreaterThan(TimeSpan.Zero));
    }

    [Test]
    public void Quota_CutsANodeOffAtItsDailyAllowance_UntilTheNextUtcDay()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 7, 23, 0, 0, TimeSpan.Zero));
        var quota = new RelayQuota(10_000, 1, clock);
        for (var i = 0; i < 4; i++)
        {
            Assert.That(quota.Charge(250_000_000).Allowed, Is.True);
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.That(quota.UsedToday, Is.EqualTo(1_000_000_000));
        Assert.That(quota.Charge(1).Allowed, Is.False);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.That(quota.UsedToday, Is.Zero);
        Assert.That(quota.Charge(1).Allowed, Is.True);
    }

    private static (SslStreamCertificateContext Context, string NodeId) Node(X509Certificate2 root)
    {
        using var key = NodeKeys.Create();
        var cert = NodeCertificate.Issue(root, new PublicKey(key), "NODE", MeshCa.MeshId(root), DateTimeOffset.UtcNow);
        using var withKey = NodeCertificate.WithKey(cert, key);
        var usable = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.EphemeralKeySet);
        return (SslStreamCertificateContext.Create(usable, null, offline: true), NodeKeys.NodeId(key));
    }

    [Test]
    public async Task Payload_TravelsEndToEndEncrypted_AndIsUnreadableToTheRelay()
    {
        using var rootKey = NodeKeys.Create();
        var root = MeshCa.CreateRoot(rootKey, DateTimeOffset.UtcNow);
        var mesh = new PeerValidator(root);
        var one = Node(root);
        var two = Node(root);

        var hub = new RelayHub(Limits);
        var seen = new MemoryStream();
        var (a, aRelay) = Wire(seen);
        var (b, bRelay) = Wire(seen);
        var relaying = Task.WhenAll(
            hub.JoinAsync(Mesh, one.NodeId, two.NodeId, Session, aRelay),
            hub.JoinAsync(Mesh, two.NodeId, one.NodeId, Session, bRelay));

        var secureA = RelayClient.SecureAsync(a, one.NodeId, two.NodeId, one.Context, mesh);
        var secureB = RelayClient.SecureAsync(b, two.NodeId, one.NodeId, two.Context, mesh);
        await using var sslA = await secureA.WaitAsync(TimeSpan.FromSeconds(20));
        await using var sslB = await secureB.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.That(NodeKeys.NodeId((X509Certificate2)sslA.RemoteCertificate!), Is.EqualTo(two.NodeId));
        Assert.That(NodeKeys.NodeId((X509Certificate2)sslB.RemoteCertificate!), Is.EqualTo(one.NodeId));
        Assert.That(sslA.NegotiatedApplicationProtocol.ToString(), Is.EqualTo(RelayClient.Alpn));

        var secret = Encoding.UTF8.GetBytes("channel bytes only the two nodes may read: 7f3c-relay-secret");
        await sslA.WriteAsync(secret);
        await sslA.FlushAsync();
        Assert.That(await ReadExactly(sslB, secret.Length), Is.EqualTo(secret));
        await sslB.WriteAsync(secret);
        await sslB.FlushAsync();
        Assert.That(await ReadExactly(sslA, secret.Length), Is.EqualTo(secret));

        byte[] relayed;
        lock (seen) relayed = seen.ToArray();
        Assert.That(relayed.Length, Is.GreaterThan(2 * secret.Length), "the relay carried the handshake and both records");
        Assert.That(relayed.AsSpan().IndexOf(secret), Is.EqualTo(-1), "the relay never sees the plaintext");
        Assert.That(relayed.AsSpan().IndexOf("relay-secret"u8), Is.EqualTo(-1));

        await sslA.DisposeAsync();
        await relaying.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Test]
    public void SecureAsync_RefusesAPeerFromAnotherMesh()
    {
        using var rootKey = NodeKeys.Create();
        using var otherKey = NodeKeys.Create();
        var root = MeshCa.CreateRoot(rootKey, DateTimeOffset.UtcNow);
        var other = MeshCa.CreateRoot(otherKey, DateTimeOffset.UtcNow);
        var one = Node(root);
        var stranger = Node(other);

        var hub = new RelayHub(Limits);
        var (a, aRelay) = Wire();
        var (b, bRelay) = Wire();
        _ = hub.JoinAsync(Mesh, one.NodeId, stranger.NodeId, Session, aRelay);
        _ = hub.JoinAsync(Mesh, stranger.NodeId, one.NodeId, Session, bRelay);

        var secureA = RelayClient.SecureAsync(a, one.NodeId, stranger.NodeId, one.Context, new PeerValidator(root));
        var secureB = RelayClient.SecureAsync(b, stranger.NodeId, one.NodeId, stranger.Context, new PeerValidator(other));
        Assert.CatchAsync(async () => await secureA.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.CatchAsync(async () => await secureB.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Test]
    public void RelayUri_UsesTheSecureWebSocketScheme_AndNamesThePeer()
    {
        var uri = RelayClient.RelayUri(new Uri("https://rdv.example:7446/"), Session, "NODEID2");
        Assert.That(uri.ToString(), Is.EqualTo($"wss://rdv.example:7446/relay/{Session}?peer=NODEID2"));
        Assert.That(RelayClient.IsTlsClient("A", "B"), Is.True);
        Assert.That(RelayClient.IsTlsClient("B", "A"), Is.False);
    }
}
