using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3705: a remote attach over a term-stream channel on an in-memory WebSocket-carrier link, through the Gateway's
/// own stream handler (frames both ways, as /sessions/{id}/stream); an ACL refusal (no such session, not shared) that doesn't fall
/// back; the fallback when there is no link; the chat-session channel's admission and JSON framing.</summary>
public sealed class MeshStreamChannelTests
{
    private const string Owner = "owner@example.com";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Test]
    public async Task TermStream_RemoteAttach_CarriesFramesBothWays()
    {
        var pipes = new MemoryPipes();
        var (dialled, accepted, _) = await ServeAsync(pipes, new TermBroadcastSettings().Share("s1", true).Mask("s1", false));
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;

        await using var stream = await TermStreamChannel.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled, "s1", watch: false).WaitAsync(Wait);
        await Send(stream, TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.MultiViewer, 80, 24, interactive: true, "viewer-1")));
        var host = await pipes.Host.WaitAsync(Wait);
        Assert.That((await TermProtocol.ReadFrameAsync(host).WaitAsync(Wait)).Kind, Is.EqualTo(TermFrameKind.Hello), "the host gets the viewer's Hello");

        await Send(host, TermProtocol.Frame(TermFrameKind.Output, "hello from the host"u8));
        var down = await TermProtocol.ReadFrameAsync(stream).WaitAsync(Wait);
        Assert.That((down.Kind, Encoding.UTF8.GetString(down.Payload)), Is.EqualTo((TermFrameKind.Output, "hello from the host")));

        await Send(stream, TermProtocol.Frame(TermFrameKind.Input, "ls\r"u8));
        var up = await TermProtocol.ReadFrameAsync(host).WaitAsync(Wait);
        Assert.That((up.Kind, Encoding.UTF8.GetString(up.Payload)), Is.EqualTo((TermFrameKind.Input, "ls\r")), "a peer may type, as with its peer token");
    }

    [TestCase("nope")]
    [TestCase("s2")]
    public async Task TermStream_AclRefusal_IsFinalAndNeverOpensThePipe(string session)
    {
        var pipes = new MemoryPipes();
        var (dialled, accepted, server) = await ServeAsync(pipes, new TermBroadcastSettings().Share("s1", true));
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;

        var refused = Assert.ThrowsAsync<StreamRefusedException>(async () =>
            await TermStreamChannel.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled, session, watch: true).WaitAsync(Wait));
        Assert.That(refused!.Reason, Is.EqualTo("no such session"), "not found and not shared look alike");
        Assert.That(pipes.Connected, Is.Zero);
        Assert.That(server.Serves(ChannelKinds.TermStream));
    }

    [Test]
    public async Task TermStream_NoLink_FallsBack()
    {
        var fallback = new MemoryStream();
        var stream = await TermStreamChannel.ConnectAsync(null, "node", "s1", watch: false, _ => Task.FromResult<Stream>(fallback)).WaitAsync(Wait);
        Assert.That(stream, Is.SameAs(fallback));
    }

    [Test]
    public async Task ChatSession_AdmitsWithItsAclAndCarriesJson()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var server = new ChannelRegistry(ChannelOptions.Default);
        ChatSessionChannel.Register(server, async (request, cancel) =>
        {
            if (request.ChatId == "private")
            {
                await request.RefuseAsync("not shared", cancel);
                return;
            }
            var channel = await request.AcceptAsync(cancel);
            while (await ChatSessionChannel.ReceiveAsync(channel, cancel) is { } message)
                await ChatSessionChannel.SendAsync(channel, new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = message["id"]?.DeepClone(), ["result"] = new JsonObject { ["chat"] = request.ChatId },
                }, cancel);
        });
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(ChannelOptions.Default);

        var refused = Assert.ThrowsAsync<StreamRefusedException>(async () => await ChatSessionChannel.OpenAsync(client, dialled, "private").WaitAsync(Wait));
        Assert.That(refused!.Reason, Is.EqualTo("not shared"));

        await using var chat = await ChatSessionChannel.OpenAsync(client, dialled, "c1").WaitAsync(Wait);
        await ChatSessionChannel.SendAsync(chat, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "chat.send", ["params"] = new JsonObject() });
        var answer = await ChatSessionChannel.ReceiveAsync(chat).AsTask().WaitAsync(Wait);
        Assert.That(answer!["id"]!.GetValue<int>(), Is.EqualTo(7));
        Assert.That(answer["result"]!["chat"]!.GetValue<string>(), Is.EqualTo("c1"));
        Assert.That(ChatSessionChannel.IsChatMethod("chat.send") && !ChatSessionChannel.IsChatMethod("cmd.send"));
    }

    /// <summary>A link pair whose accepting side serves term-stream with the Gateway's handler over one session, "s1".</summary>
    private static async Task<(WssPeerLink Dialled, WssPeerLink Accepted, ChannelRegistry Server)> ServeAsync(MemoryPipes pipes, TermBroadcastSettings broadcast)
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        var services = new GatewayServices
        {
            Options = new GatewayOptions { Owner = Owner },
            Tokens = new GatewayTokens(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()),
            OwnerKey = Enumerable.Range(100, 32).Select(i => (byte)i).ToArray(),
            Grants = new OwnerOnlyGrants(Owner),
            Sessions = new OneSession(new TermSessionRecord
            {
                Id = "s1", HostPid = 1, Pipe = TermProtocol.PipeName("s1"), Title = "a session", Repo = "MindAttic.Orchestrator",
                Cols = 120, Rows = 30, StartedUtc = DateTime.UtcNow,
            }),
            Pipes = pipes,
            Log = new GatewayLog(null),
            Audit = NoAudit.Instance,
            AuditInterval = TimeSpan.FromSeconds(10),
            Broadcast = new FixedBroadcast(broadcast),
            Watchers = new WatcherBoard(null, null),
        };
        var server = new ChannelRegistry(ChannelOptions.Default);
        GatewayTermChannel.Register(server, services, _ => "PEER", _ => false);
        _ = server.ServeAsync(accepted);
        return (dialled, accepted, server);
    }

    private static async Task Send(Stream stream, byte[] frame)
    {
        await stream.WriteAsync(frame);
        await stream.FlushAsync();
    }

    private sealed class OneSession(TermSessionRecord session) : ISessionSource
    {
        public IReadOnlyList<TermSessionRecord> Enumerate() => [session];
        public TermSessionRecord? Get(string id) => id == session.Id ? session : null;
    }

    /// <summary>Hands the gateway one end of an in-memory duplex pipe and keeps the host's end for the test.</summary>
    private sealed class MemoryPipes : IPipeConnector
    {
        private readonly TaskCompletionSource<Stream> host = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Connected;

        public Task<Stream> Host => host.Task;

        public Task<Stream> ConnectAsync(TermSessionRecord session, CancellationToken ct)
        {
            Interlocked.Increment(ref Connected);
            var a = new Pipe();
            var b = new Pipe();
            host.TrySetResult(new Duplex(b.Reader, a.Writer));
            return Task.FromResult<Stream>(new Duplex(a.Reader, b.Writer));
        }
    }

    private sealed class Duplex(PipeReader reader, PipeWriter writer) : Stream
    {
        private readonly Stream input = reader.AsStream(), output = writer.AsStream();

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => input.ReadAsync(buffer, ct);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => input.ReadAsync(buffer, offset, count, ct);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => output.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => output.WriteAsync(buffer, offset, count, ct);
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken ct) => output.FlushAsync(ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                input.Dispose();
                output.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
