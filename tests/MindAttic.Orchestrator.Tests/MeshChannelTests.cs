using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3702: typed channels over a peer link through one ChannelRegistry: many at once on one link, a slow reader
/// holding up only its own channel (credit flow control on the WebSocket carrier), the framing round trip, and refusals for an
/// unknown or unserved kind, a peer not allowed it and a second rpc on the link.</summary>
public sealed class MeshChannelTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    internal static PeerLinkSecurity Node(X509Certificate2 root)
    {
        using var key = NodeKeys.Create();
        var cert = NodeCertificate.Issue(root, new PublicKey(key), "NODE", MeshCa.MeshId(root), DateTimeOffset.UtcNow);
        using var withKey = NodeCertificate.WithKey(cert, key);
        var usable = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.EphemeralKeySet);
        return new PeerLinkSecurity(NodeKeys.NodeId(key), SslStreamCertificateContext.Create(usable, null, offline: true), new PeerValidator(root, _ => false), _ => false);
    }

    internal static X509Certificate2 Root()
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

    /// <summary>Two ends of a WebSocket-carrier link between two members of one mesh, over an in-memory carrier.</summary>
    internal static async Task<(WssPeerLink Dialled, WssPeerLink Accepted)> WssPair(PeerLinkOptions options)
    {
        var root = Root();
        return await WssPair(options, Node(root), Node(root));
    }

    /// <summary>The same, between <paramref name="one"/> (which dials) and <paramref name="two"/>, members of one mesh.</summary>
    internal static async Task<(WssPeerLink Dialled, WssPeerLink Accepted)> WssPair(PeerLinkOptions options, PeerLinkSecurity one, PeerLinkSecurity two)
    {
        var up = new Pipe();
        var down = new Pipe();
        var accepting = WssPeerLink.AcceptAsync(new Duplex(up.Reader.AsStream(), down.Writer.AsStream()), PeerPaths.Direct, two, options);
        var dialled = await WssPeerLink.OverAsync(new Duplex(down.Reader.AsStream(), up.Writer.AsStream()), true, two.NodeId, PeerPaths.Direct, one, options).WaitAsync(Wait);
        return (dialled, await accepting.WaitAsync(Wait));
    }

    private static async Task Echo(PeerChannel channel, CancellationToken cancel)
    {
        while (await channel.ReceiveAsync(cancel) is { } message) await channel.SendAsync(message, cancel);
    }

    private static async Task<string> Ask(PeerChannel channel, string text)
    {
        await channel.SendAsync(Encoding.UTF8.GetBytes(text));
        var answer = await channel.ReceiveAsync().AsTask().WaitAsync(Wait);
        return Encoding.UTF8.GetString(answer!);
    }

    [Test]
    public async Task Framing_RoundTrip_KeepsEveryMessageWhole()
    {
        var big = new byte[1024 * 1024 + 3];
        Random.Shared.NextBytes(big);
        var messages = new[] { Array.Empty<byte>(), Encoding.UTF8.GetBytes("hello"), big };
        var limit = ChannelOptions.Default.MaxMessage;
        using var wire = new MemoryStream();
        foreach (var message in messages) await ChannelFraming.WriteAsync(wire, message, limit);
        await ChannelFraming.WriteJsonAsync(wire, new ChannelOpen("term-stream", new Dictionary<string, string> { ["session"] = "s1" }), limit);
        wire.Position = 0;

        foreach (var message in messages) Assert.That(await ChannelFraming.ReadAsync(wire, limit), Is.EqualTo(message));
        var open = await ChannelFraming.ReadJsonAsync<ChannelOpen>(wire, limit);
        Assert.That(open.Kind, Is.EqualTo("term-stream"));
        Assert.That(open.Meta!["session"], Is.EqualTo("s1"));
        Assert.That(await ChannelFraming.ReadAsync(wire, limit), Is.Null, "a clean end reads as no message");

        wire.Position = 0;
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await ChannelFraming.ReadAsync(wire, limit);
            await ChannelFraming.ReadAsync(wire, limit);
            await ChannelFraming.ReadAsync(wire, 1024);
        }, "a message over the limit is refused");
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await ChannelFraming.WriteAsync(new MemoryStream(), big, 1024));
    }

    [Test]
    public void Kinds_PutRpcAndUiSyncBeforeBulk()
    {
        Assert.That(ChannelKinds.Rpc.Priority, Is.LessThan(ChannelKinds.TermStream.Priority));
        Assert.That(ChannelKinds.UiSync.Priority, Is.LessThan(ChannelKinds.TermStream.Priority));
        Assert.That(ChannelKinds.TermStream.Priority, Is.LessThan(ChannelKinds.FileTransfer.Priority));
        Assert.That(ChannelKinds.Deploy.Priority, Is.EqualTo(ChannelPriority.Low));
        Assert.That(ChannelKinds.Find("chat-session"), Is.SameAs(ChannelKinds.ChatSession));
        Assert.That(ChannelKinds.Find("nope"), Is.Null);
    }

    [Test]
    public async Task Wss_ManyConcurrentChannels_EachCarriesOnlyItsOwnMessages()
    {
        var (dialled, accepted) = await WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var server = new ChannelRegistry(ChannelOptions.Default);
        server.Register(ChannelKinds.TermStream, Echo);
        server.Register(ChannelKinds.Rpc, Echo);
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(ChannelOptions.Default);

        await using var rpc = await client.OpenAsync(dialled, ChannelKinds.Rpc).WaitAsync(Wait);
        var channels = await Task.WhenAll(Enumerable.Range(0, 64).Select(i =>
            client.OpenAsync(dialled, ChannelKinds.TermStream, new Dictionary<string, string> { ["session"] = $"s{i}" })));
        var answers = await Task.WhenAll(channels.Select(async (channel, i) =>
        {
            var got = new List<string>();
            for (var n = 0; n < 5; n++) got.Add(await Ask(channel, $"channel {i} message {n}"));
            return got;
        })).WaitAsync(Wait);

        for (var i = 0; i < channels.Length; i++)
            Assert.That(answers[i], Is.EqualTo(Enumerable.Range(0, 5).Select(n => $"channel {i} message {n}")), $"channel {i} carries only its own");
        Assert.That(await Ask(rpc, "ping"), Is.EqualTo("ping"));
        foreach (var channel in channels) await channel.DisposeAsync();
    }

    [Test]
    public async Task Wss_ASlowReader_HoldsUpOnlyItsOwnChannel()
    {
        var options = PeerLinkOptions.Default with { ChannelWindow = 16 * 1024 };
        var (dialled, accepted) = await WssPair(options);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var startReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bulkReceived = 0L;
        var server = new ChannelRegistry(ChannelOptions.Default);
        server.Register(ChannelKinds.Rpc, Echo);
        server.Register(ChannelKinds.FileTransfer, async (channel, cancel) =>
        {
            await startReading.Task;
            while (await channel.ReceiveAsync(cancel) is { } chunk) Interlocked.Add(ref bulkReceived, chunk.Length);
        });
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(ChannelOptions.Default);

        await using var bulk = await client.OpenAsync(dialled, ChannelKinds.FileTransfer).WaitAsync(Wait);
        await using var rpc = await client.OpenAsync(dialled, ChannelKinds.Rpc).WaitAsync(Wait);
        var chunk = new byte[64 * 1024];
        var sending = Task.Run(async () =>
        {
            for (var i = 0; i < 16; i++) await bulk.SendAsync(chunk);
        });

        await Task.Delay(300);
        Assert.That(sending.IsCompleted, Is.False, "the bulk sender waits on its reader's credit");
        for (var i = 0; i < 20; i++) Assert.That(await Ask(rpc, $"ping {i}"), Is.EqualTo($"ping {i}"), "rpc keeps flowing past the stalled channel");

        startReading.SetResult();
        await sending.WaitAsync(Wait);
        await bulk.DisposeAsync();
        var expected = 16L * chunk.Length;
        var until = DateTime.UtcNow + Wait;
        while (Interlocked.Read(ref bulkReceived) < expected && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.That(Interlocked.Read(ref bulkReceived), Is.EqualTo(expected), "once read, every byte arrives");
    }

    [Test]
    public async Task Wss_RefusesUnknownUnservedDisallowedAndASecondRpc()
    {
        var (dialled, accepted) = await WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var server = new ChannelRegistry(ChannelOptions.Default);
        var hold = new TaskCompletionSource();
        server.Register(ChannelKinds.Rpc, async (_, _) => await hold.Task);
        server.Register(ChannelKinds.Deploy, Echo, allowed: _ => false);
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(ChannelOptions.Default);

        await using var rpc = await client.OpenAsync(dialled, ChannelKinds.Rpc).WaitAsync(Wait);
        var second = Assert.ThrowsAsync<ChannelRefusedException>(async () => await client.OpenAsync(dialled, ChannelKinds.Rpc).WaitAsync(Wait));
        Assert.That(second!.Reason, Does.Contain("already open"));
        var deploy = Assert.ThrowsAsync<ChannelRefusedException>(async () => await client.OpenAsync(dialled, ChannelKinds.Deploy).WaitAsync(Wait));
        Assert.That(deploy!.Reason, Does.Contain("not allowed"));
        var unserved = Assert.ThrowsAsync<ChannelRefusedException>(async () => await client.OpenAsync(dialled, ChannelKinds.ChatSession).WaitAsync(Wait));
        Assert.That(unserved!.Reason, Does.Contain("doesn't serve"));
        var unknown = Assert.ThrowsAsync<ChannelRefusedException>(async () =>
            await client.OpenAsync(dialled, new ChannelKind("telepathy", ChannelPriority.Normal, false)).WaitAsync(Wait));
        Assert.That(unknown!.Reason, Does.Contain("unknown"));
        hold.SetResult();
    }

    [Test]
    public async Task Wss_RefusesChannelsPastThePerLinkLimit()
    {
        var (dialled, accepted) = await WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var limited = ChannelOptions.Default with { MaxPerLink = 4 };
        var server = new ChannelRegistry(limited);
        server.Register(ChannelKinds.TermStream, Echo);
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(limited);

        var open = new List<PeerChannel>();
        for (var i = 0; i < 4; i++) open.Add(await client.OpenAsync(dialled, ChannelKinds.TermStream).WaitAsync(Wait));
        Assert.ThrowsAsync<ChannelRefusedException>(async () => await client.OpenAsync(dialled, ChannelKinds.TermStream).WaitAsync(Wait));
        await open[0].DisposeAsync();
        var until = DateTime.UtcNow + Wait;
        PeerChannel? again = null;
        while (again is null && DateTime.UtcNow < until)
        {
            try { again = await client.OpenAsync(dialled, ChannelKinds.TermStream).WaitAsync(Wait); }
            catch (ChannelRefusedException) { await Task.Delay(20); }
        }
        Assert.That(again, Is.Not.Null, "a slot frees once a channel ends");
        Assert.That(await Ask(again!, "after"), Is.EqualTo("after"));
        foreach (var channel in open.Skip(1).Append(again!)) await channel.DisposeAsync();
    }

    [Test]
    public async Task Quic_CarriesChannelsTheSameWay()
    {
        if (!QuicPeerLink.IsSupported) Assert.Ignore("QUIC (MsQuic) isn't available on this machine");
        var root = Root();
        var one = Node(root);
        var two = Node(root);
        await using var listener = await QuicPeerListener.ListenAsync(new IPEndPoint(IPAddress.Loopback, 0), two, PeerLinkOptions.Default);
        var accepting = listener.AcceptAsync(PeerPaths.Lan);
        await using var dialled = await QuicPeerLink.DialAsync(listener.LocalEndPoint, two.NodeId, PeerPaths.Lan, one, PeerLinkOptions.Default).WaitAsync(Wait);
        await using var accepted = await accepting.WaitAsync(Wait);
        var server = new ChannelRegistry(ChannelOptions.Default);
        server.Register(ChannelKinds.TermStream, Echo);
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(ChannelOptions.Default);

        var channels = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => client.OpenAsync(dialled, ChannelKinds.TermStream))).WaitAsync(Wait);
        for (var i = 0; i < channels.Length; i++) Assert.That(await Ask(channels[i], $"quic {i}"), Is.EqualTo($"quic {i}"));
        foreach (var channel in channels) await channel.DisposeAsync();
    }
}
