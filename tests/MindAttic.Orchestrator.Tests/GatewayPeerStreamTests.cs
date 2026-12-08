using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>GET /mesh/peers/{machine}/sessions/{id}/stream</c> (M.ORCH-T3880): the machine resolved through the roster, no link
/// told apart from no member, and TermHost frames pumped both ways as read, refresh tokens dropped.</summary>
public sealed class GatewayPeerStreamTests
{
    private static readonly RosterMember Omni = new("node-omni", "OMNI", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    [Test]
    public async Task A_machine_the_roster_doesnt_name_or_refuses_is_null_and_one_with_no_link_throws()
    {
        var revoked = new RosterBody("mesh", 2, [Omni], [new RosterRevocation("node-omni", "lost", DateTimeOffset.UtcNow.AddMinutes(-1), "test")]);
        Assert.That(await GatewayPeerStream.For(null, () => null)("omni", "s1", false, default), Is.Null);
        Assert.That(await GatewayPeerStream.For(null, () => new RosterBody("mesh", 1, [Omni], []))("other", "s1", false, default), Is.Null);
        Assert.That(await GatewayPeerStream.For(null, () => revoked)("omni", "s1", false, default), Is.Null, "a revoked member isn't reached");
        Assert.ThrowsAsync<NoPeerLinkException>(() => GatewayPeerStream.For(null, () => new RosterBody("mesh", 1, [Omni], []))("omni", "s1", false, default));
    }

    [Test]
    public async Task Frames_cross_both_ways_as_read_and_refresh_tokens_are_dropped()
    {
        var hello = new byte[] { 3, 0, 80, 0, 24, 0, 1 };
        var fromViewer = new MemoryStream([
            .. TermProtocol.Frame(TermFrameKind.Hello, hello),
            .. TermProtocol.Frame(TermFrameKind.RefreshToken, "token"u8),
            .. TermProtocol.Frame(TermFrameKind.Input, "x"u8),
        ]);
        var fromPeer = new MemoryStream(TermProtocol.Frame(TermFrameKind.Output, "hi"u8));
        var toPeer = new MemoryStream();
        var toViewer = new MemoryStream();

        await GatewayPeerStream.PumpAsync(new Duplex(fromViewer, toViewer), new Duplex(fromPeer, toPeer), default);

        toPeer.Position = 0;
        var first = await TermProtocol.ReadFrameAsync(toPeer);
        Assert.That((first.Kind, first.Payload), Is.EqualTo((TermFrameKind.Hello, hello)), "the Hello's flags kept");
        var second = await TermProtocol.ReadFrameAsync(toPeer);
        Assert.That(second.Kind, Is.EqualTo(TermFrameKind.Input), "the refresh token dropped");
    }

    /// <summary>Reads from one stream and writes to another.</summary>
    private sealed class Duplex(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
