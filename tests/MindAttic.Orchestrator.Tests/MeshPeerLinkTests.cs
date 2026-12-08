using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3700: a peer link is mutual TLS 1.3 between two members of one mesh, over QUIC or inside a WebSocket, with the
/// same streams on both carriers; a certificate from another mesh or a revoked node is refused; one link per pair is kept, the one
/// dialled by the lower NodeId; redials back off between the bounds.</summary>
public sealed class MeshPeerLinkTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly PeerLinkOptions Options = PeerLinkOptions.Default;

    private static PeerLinkSecurity Node(X509Certificate2 root, X509Certificate2? trust = null, Func<string, bool>? refuses = null)
    {
        using var key = NodeKeys.Create();
        var cert = NodeCertificate.Issue(root, new PublicKey(key), "NODE", MeshCa.MeshId(root), DateTimeOffset.UtcNow);
        using var withKey = NodeCertificate.WithKey(cert, key);
        var usable = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.EphemeralKeySet);
        refuses ??= _ => false;
        return new PeerLinkSecurity(NodeKeys.NodeId(key), SslStreamCertificateContext.Create(usable, null, offline: true), new PeerValidator(trust ?? root, refuses), refuses);
    }

    private static X509Certificate2 Root()
    {
        using var key = NodeKeys.Create();
        return MeshCa.CreateRoot(key, DateTimeOffset.UtcNow);
    }

    private sealed class Duplex(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => input.ReadAsync(buffer, cancel);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default) => output.WriteAsync(buffer, cancel);
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken cancel) => output.FlushAsync(cancel);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) { input.Dispose(); output.Dispose(); }
            base.Dispose(disposing);
        }
    }

    private static (Stream A, Stream B) Carrier()
    {
        var up = new Pipe();
        var down = new Pipe();
        return (new Duplex(down.Reader.AsStream(), up.Writer.AsStream()), new Duplex(up.Reader.AsStream(), down.Writer.AsStream()));
    }

    private static async Task<string> RoundTrip(IPeerLink from, IPeerLink to, string text)
    {
        await using var outbound = await from.OpenStreamAsync();
        var bytes = Encoding.UTF8.GetBytes(text);
        await outbound.WriteAsync(bytes);
        await outbound.FlushAsync();
        await using var inbound = await to.AcceptStreamAsync().AsTask().WaitAsync(Wait);
        var got = new byte[bytes.Length];
        await inbound.ReadExactlyAsync(got).AsTask().WaitAsync(Wait);
        return Encoding.UTF8.GetString(got);
    }

    [Test]
    public async Task Quic_MutualAuth_BothSidesKnowThePeer_AndStreamsCarryBytes()
    {
        if (!QuicPeerLink.IsSupported) Assert.Ignore("QUIC (MsQuic) isn't available on this machine");
        var root = Root();
        var one = Node(root);
        var two = Node(root);
        await using var listener = await QuicPeerListener.ListenAsync(new IPEndPoint(IPAddress.Loopback, 0), two, Options);
        var accepting = listener.AcceptAsync(PeerPaths.Lan);
        await using var dialled = await QuicPeerLink.DialAsync(listener.LocalEndPoint, two.NodeId, PeerPaths.Lan, one, Options).WaitAsync(Wait);
        await using var accepted = await accepting.WaitAsync(Wait);

        Assert.That(dialled.PeerNodeId, Is.EqualTo(two.NodeId));
        Assert.That(accepted.PeerNodeId, Is.EqualTo(one.NodeId));
        Assert.That(dialled.DialledBy, Is.EqualTo(one.NodeId));
        Assert.That(accepted.DialledBy, Is.EqualTo(one.NodeId));
        Assert.That(await RoundTrip(dialled, accepted, "hello over quic"), Is.EqualTo("hello over quic"));
        Assert.That(await RoundTrip(accepted, dialled, "and back"), Is.EqualTo("and back"));
        Assert.That(dialled.Metrics.Carrier, Is.EqualTo("quic"));
        Assert.That(dialled.Metrics.Path, Is.EqualTo(PeerPaths.Lan));
        Assert.That(dialled.Metrics.BytesSent, Is.GreaterThanOrEqualTo("hello over quic".Length));
        Assert.That(dialled.Metrics.BytesReceived, Is.GreaterThanOrEqualTo("and back".Length));
    }

    [Test]
    public async Task Quic_RefusesACertificateFromAnotherMesh()
    {
        if (!QuicPeerLink.IsSupported) Assert.Ignore("QUIC (MsQuic) isn't available on this machine");
        var root = Root();
        var other = Root();
        var two = Node(root);
        var stranger = Node(other, trust: other);
        await using var listener = await QuicPeerListener.ListenAsync(new IPEndPoint(IPAddress.Loopback, 0), two, Options);
        var accepting = listener.AcceptAsync();
        Assert.CatchAsync(async () => await QuicPeerLink.DialAsync(listener.LocalEndPoint, two.NodeId, PeerPaths.Lan, stranger, Options).WaitAsync(Wait));
        Assert.CatchAsync(async () => await accepting.WaitAsync(Wait));
    }

    [Test]
    public async Task Quic_RefusesTheWrongNode()
    {
        if (!QuicPeerLink.IsSupported) Assert.Ignore("QUIC (MsQuic) isn't available on this machine");
        var root = Root();
        var one = Node(root);
        var two = Node(root);
        var three = Node(root);
        await using var listener = await QuicPeerListener.ListenAsync(new IPEndPoint(IPAddress.Loopback, 0), two, Options);
        _ = listener.AcceptAsync();
        Assert.CatchAsync(async () => await QuicPeerLink.DialAsync(listener.LocalEndPoint, three.NodeId, PeerPaths.Lan, one, Options).WaitAsync(Wait));
    }

    [Test]
    public async Task Wss_CarriesTheSameStreams_ManyAtOnce_AndEndsThem()
    {
        var root = Root();
        var one = Node(root);
        var two = Node(root);
        var (a, b) = Carrier();
        var accepting = WssPeerLink.AcceptAsync(b, PeerPaths.Direct, two, Options);
        await using var dialled = await WssPeerLink.OverAsync(a, true, two.NodeId, PeerPaths.Direct, one, Options).WaitAsync(Wait);
        await using var accepted = await accepting.WaitAsync(Wait);

        Assert.That(dialled.PeerNodeId, Is.EqualTo(two.NodeId));
        Assert.That(accepted.PeerNodeId, Is.EqualTo(one.NodeId));
        Assert.That(accepted.DialledBy, Is.EqualTo(one.NodeId));
        Assert.That(dialled.Metrics.Carrier, Is.EqualTo("wss"));

        var outbound = new List<Stream>();
        for (var i = 0; i < 3; i++) outbound.Add(await dialled.OpenStreamAsync());
        var inbound = new List<Stream>();
        for (var i = 0; i < 3; i++) inbound.Add(await accepted.AcceptStreamAsync().AsTask().WaitAsync(Wait));
        var big = new byte[3 * LinkMux.MaxPayload + 17];
        Random.Shared.NextBytes(big);
        for (var i = 2; i >= 0; i--) await outbound[i].WriteAsync(i == 1 ? big : Encoding.UTF8.GetBytes($"stream {i}"));
        for (var i = 0; i < 3; i++)
        {
            var expected = i == 1 ? big : Encoding.UTF8.GetBytes($"stream {i}");
            var got = new byte[expected.Length];
            await inbound[i].ReadExactlyAsync(got).AsTask().WaitAsync(Wait);
            Assert.That(got, Is.EqualTo(expected), $"stream {i} carries only its own bytes");
        }
        Assert.That(await RoundTrip(accepted, dialled, "opened by the accepting side"), Is.EqualTo("opened by the accepting side"));

        await outbound[0].DisposeAsync();
        Assert.That(await inbound[0].ReadAsync(new byte[1]).AsTask().WaitAsync(Wait), Is.Zero, "a fin ends the peer's reads");
        Assert.That(dialled.Metrics.BytesSent, Is.GreaterThanOrEqualTo(big.Length));
    }

    [Test]
    public void Wss_RefusesACertificateFromAnotherMesh()
    {
        var root = Root();
        var other = Root();
        var two = Node(root);
        var stranger = Node(other, trust: other);
        var (a, b) = Carrier();
        var accepting = WssPeerLink.AcceptAsync(b, PeerPaths.Direct, two, Options);
        var dialling = WssPeerLink.OverAsync(a, true, two.NodeId, PeerPaths.Direct, stranger, Options);
        Assert.CatchAsync(async () => await accepting.WaitAsync(Wait));
        Assert.CatchAsync(async () => await dialling.WaitAsync(Wait));
    }

    [Test]
    public void Wss_RefusesANodeTheRosterRevoked()
    {
        var root = Root();
        var one = Node(root);
        var two = Node(root, refuses: id => id == one.NodeId);
        var (a, b) = Carrier();
        var accepting = WssPeerLink.AcceptAsync(b, PeerPaths.Direct, two, Options);
        var dialling = WssPeerLink.OverAsync(a, true, two.NodeId, PeerPaths.Direct, one, Options);
        Assert.CatchAsync(async () => await accepting.WaitAsync(Wait));
        Assert.CatchAsync(async () => await dialling.WaitAsync(Wait));
    }

    private sealed class FakeLink(string peer, string dialledBy) : IPeerLink
    {
        private readonly TaskCompletionSource<string> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string PeerNodeId => peer;
        public string DialledBy => dialledBy;
        public bool IsOpen => !closed.Task.IsCompleted;
        public Task<string> Closed => closed.Task;
        public PeerLinkMetrics Metrics => new(TimeSpan.Zero, 0, 0, "fake", PeerPaths.Lan);
        public ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public void ReportRtt(TimeSpan rtt) { }
        public ValueTask CloseAsync(string reason) { closed.TrySetResult(reason); return ValueTask.CompletedTask; }
        public ValueTask DisposeAsync() => CloseAsync("disposed");
    }

    [Test]
    public async Task Manager_KeepsOneLinkPerPair_TheOneDialledByTheLowerNodeId()
    {
        var self = Node(Root());
        var higher = self.NodeId + "Z";
        var lower = "0" + self.NodeId;
        await using var manager = new PeerConnectionManager(self, Options);

        var mine = new FakeLink(higher, self.NodeId);
        var theirs = new FakeLink(higher, higher);
        Assert.That(manager.Adopt(theirs), Is.SameAs(theirs));
        Assert.That(manager.Adopt(mine), Is.SameAs(mine), "this node is the lower NodeId, so its own dial wins");
        Assert.That(theirs.IsOpen, Is.False);
        Assert.That(manager.Adopt(new FakeLink(higher, higher)), Is.SameAs(mine));

        var fromLower = new FakeLink(lower, lower);
        Assert.That(manager.Adopt(fromLower), Is.SameAs(fromLower));
        var toLower = new FakeLink(lower, self.NodeId);
        Assert.That(manager.Adopt(toLower), Is.SameAs(fromLower), "the peer is the lower NodeId, so its dial wins");
        Assert.That(toLower.IsOpen, Is.False);

        await fromLower.CloseAsync("dropped");
        await Task.Delay(50);
        Assert.That(manager.Link(lower), Is.Null);
        Assert.That(manager.Links, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Manager_RefusesARevokedPeer_AndClosesLinksTheRosterNowRefuses()
    {
        var refused = new HashSet<string>();
        var self = Node(Root(), refuses: refused.Contains);
        await using var manager = new PeerConnectionManager(self, Options);
        refused.Add("BAD");
        Assert.Catch(() => manager.Adopt(new FakeLink("BAD", "BAD")));

        var link = new FakeLink("GOOD", "GOOD");
        manager.Adopt(link);
        refused.Add("GOOD");
        await manager.CloseRefusedAsync();
        Assert.That(link.IsOpen, Is.False);
    }

    [Test]
    public void Backoff_DoublesFromTheMinimum_JittersAndStopsAtTheMaximum()
    {
        var min = TimeSpan.FromMilliseconds(500);
        var max = TimeSpan.FromSeconds(30);
        Assert.That(PeerConnectionManager.Backoff(0, min, max, 1), Is.EqualTo(min));
        Assert.That(PeerConnectionManager.Backoff(0, min, max, 0), Is.EqualTo(min), "never under the minimum");
        Assert.That(PeerConnectionManager.Backoff(3, min, max, 1), Is.EqualTo(TimeSpan.FromSeconds(4)));
        Assert.That(PeerConnectionManager.Backoff(3, min, max, 0), Is.EqualTo(TimeSpan.FromSeconds(2)));
        Assert.That(PeerConnectionManager.Backoff(50, min, max, 1), Is.EqualTo(max));
        Assert.That(PeerConnectionManager.Backoff(50, min, max, 0.5), Is.EqualTo(TimeSpan.FromSeconds(22.5)));
    }

    [Test]
    public void LinkUri_IsTheGatewaysMeshLink()
    {
        Assert.That(WssPeerLink.LinkUri(new Uri("https://peer.example:7443/")).ToString(), Is.EqualTo("wss://peer.example:7443/mesh/link"));
    }
}
